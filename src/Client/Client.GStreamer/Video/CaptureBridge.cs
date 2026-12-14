using System.Diagnostics;
using Gst;
using Client.GStreamer.Interop;

namespace Client.GStreamer.Video;

/// <summary>
/// Carries the frames of a capture chain that ends in an appsink over to an appsrc, from which the
/// rest of the branch continues. The buffers are handed over as they are, nothing is copied.
/// </summary>
/// <remarks>
/// The two halves negotiate their formats separately, which is the point. pipewiresrc turns
/// whatever the elements after it would accept into the format it asks the compositor for, and
/// the size limits of a scaler or an encoder make that request fail: the capture never starts,
/// with not-negotiated. Ending the chain in a sink that takes any size keeps the request to what
/// is known to work, and the appsrc side is free to scale and encode.
/// </remarks>
internal sealed class CaptureBridge : IDisposable
{
    private static readonly TimeSpan ReportInterval = TimeSpan.FromSeconds(5);

    private readonly AppSinkReader _reader;
    private readonly Element _source;
    private readonly Action<double, string>? _onRate;
    private readonly Stopwatch _rateClock = Stopwatch.StartNew();
    private int _frames;
    private readonly int? _encoderFramerate;
    private Caps? _captureCaps;
    private Caps? _encoderCaps;

    /// <param name="sink">The appsink the capture chain ends in.</param>
    /// <param name="source">The appsrc the rest of the branch starts from. The bridge takes over the wrapper.</param>
    /// <param name="onError">Receives a failure to hand a frame over, on the thread of the bridge.</param>
    /// <param name="onRate">
    /// Receives every few seconds how many frames per second the capture delivers and their caps.
    /// </param>
    /// <param name="encoderFramerate">
    /// The rate told to the encoder in place of the one of the capture, or null to leave it. The
    /// timestamps stay those of the capture.
    /// </param>
    public CaptureBridge(Element sink, Element source, Action<Exception> onError, Action<double, string>? onRate = null,
        int? encoderFramerate = null)
    {
        _source = source;
        _onRate = onRate;
        _encoderFramerate = encoderFramerate;

        // A push is refused while the branch is not running; the next frame is tried again
        _reader = new AppSinkReader(sink, "capture_bridge", Forward, onError);
    }

    private void Forward(Sample sample)
    {
        if (_encoderFramerate is { } framerate)
            PushWithFramerate(sample, framerate);
        else
            GstApp.PushSample(_source, sample);

        _frames++;

        if (_onRate == null || _rateClock.Elapsed < ReportInterval)
            return;

        using var caps = sample.GetCaps();
        _onRate(_frames / _rateClock.Elapsed.TotalSeconds, caps?.ToString() ?? "");
        _frames = 0;
        _rateClock.Restart();
    }

    // PipeWire's VFR caps say 0/1. VA H.264 substitutes 30 fps for that, including in the driver's rate
    // control, even when we forward 120 fps. The rate is told on the encoder side only: the timestamps,
    // the GPU buffer, the features of the caps and the segment stay
    private void PushWithFramerate(Sample sample, int framerate)
    {
        using var inputCaps = sample.GetCaps();

        if (inputCaps == null)
        {
            GstApp.PushSample(_source, sample);
            return;
        }

        if (_captureCaps == null || !_captureCaps.IsEqual(inputCaps))
        {
            _captureCaps?.Dispose();
            _encoderCaps?.Dispose();
            _captureCaps = inputCaps.Copy();
            _encoderCaps = inputCaps.Copy()!;
            using var rateCaps = Caps.FromString(FormattableString.Invariant($"video/x-raw,framerate={framerate}/1"))!;
            using var rateStructure = rateCaps.GetStructure(0);
            using var value = rateStructure.GetValue("framerate");
            _encoderCaps.SetValue("framerate", in value);
        }

        using var forwarded = sample.Copy()!;
        forwarded.SetCaps(_encoderCaps!);
        GstApp.PushSample(_source, forwarded);
    }

    /// <summary>
    /// Stops the thread. Call before the elements are shut down.
    /// </summary>
    public void Dispose()
    {
        _reader.Dispose();
        _captureCaps?.Dispose();
        _encoderCaps?.Dispose();
        _source.Dispose();
    }
}
