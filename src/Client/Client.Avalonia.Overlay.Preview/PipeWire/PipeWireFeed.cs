using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using Client.Application.Ports;
using Client.Core.Media;
using Client.GStreamer.Interop;
using Client.GStreamer.Video;
using Gst;
using Microsoft.Extensions.Logging;

namespace Client.Avalonia.Overlay.Preview;

/// <summary>
/// A direct PipeWire capture for measuring the source without the send branch. The callbacks come on the threads
/// of GStreamer.
/// </summary>
internal sealed class PipeWireFeed : IDisposable
{
    private const string Name = "pipewire_preview";
    private const double ReportSeconds = 2;

    private readonly PipeWireFeedOptions _options;
    private readonly Action<RawVideoFrame> _onFrame;
    private readonly Action<PipeWireRates> _onRates;
    private readonly Action<Exception> _onError;
    private readonly ILogger _logger;

    private readonly Pipeline _pipeline;
    private readonly Element _source;
    private readonly Element? _sink;
    // Kept here: GStreamer holds only the native side of the callback
    private readonly PadProbeCallback _sourceProbe;
    private readonly VideoFramePump? _pump;
    private readonly GstBusWatcher _bus;
    private readonly FramePace _pace;

    // Since the last report
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private int _received;
    private int _delivered;
    private int _presented;
    private double _handoffMs;

    public PipeWireFeed(PipeWireVideoInput input, PipeWireFeedOptions options, Action<RawVideoFrame> onFrame,
        Action<PipeWireRates> onRates, Action<Exception> onError, ILogger logger)
    {
        _options = options;
        _onFrame = onFrame;
        _onRates = onRates;
        _onError = onError;
        _logger = logger;
        _pace = new FramePace(options.FramerateLimit);
        _sourceProbe = OnSourceBuffer;
        _pipeline = Pipeline.New(Name);

        try
        {
            var dmaBufCaps = options.IsDmaBuf ? GetDmaBufCaps(options.IsCaptureOnly) : null;
            using var capture = Global.ParseBinFromDescription(Describe(options), true)
                ?? throw new InvalidOperationException("Cannot create PipeWire preview.");
            _pipeline.Add(capture);

            if (dmaBufCaps != null)
                ApplyDmaBufCaps(capture, dmaBufCaps);

            _source = capture.GetByName("capture") ?? throw new InvalidOperationException("Missing PipeWire source.");
            _source.SetProperty("fd", input.Remote.DangerousGetHandle().ToInt32());
            _source.SetProperty("path", input.NodeId.ToString(CultureInfo.InvariantCulture));

            logger.LogInformation("PipeWire preview: {Options}", options);

            using (var pad = _source.GetStaticPad("src")
                             ?? throw new InvalidOperationException("Missing PipeWire source pad."))
                pad.AddProbe(PadProbeType.Buffer, _sourceProbe);

            if (!options.IsCaptureOnly)
            {
                _sink = capture.GetByName("preview") ?? throw new InvalidOperationException("Missing preview sink.");
                _pump = new VideoFramePump(_sink, options.IsDmaBuf ? VideoSurfaceKinds.DmaBuf : VideoSurfaceKinds.None,
                    Name, OnFrame, onError,
                    (kind, _) => onError(new InvalidOperationException($"Cannot deliver {kind} PipeWire frames.")));
            }

            _bus = new GstBusWatcher(_pipeline.GetBus(), GstFailure.Types, OnBusMessage, Name, logger);

            if (_pipeline.SetState(State.Playing) == StateChangeReturn.Failure)
                throw new InvalidOperationException("PipeWire pipeline failed to start.");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        _pump?.Dispose();
        _pipeline.SetState(State.Null);
        _bus?.Dispose();
        _source?.Dispose();
        _pipeline.Dispose();
    }

    private static string Describe(PipeWireFeedOptions options)
    {
        // Let the compositor run at the display refresh (165/180 Hz included). The rate is limited
        // on the way to the surface, without retaining another PipeWire buffer in videorate.
        // A scalar max-framerate is an exact SPA constraint, not a ceiling.
        // A range intersects the compositor's native maximum (e.g. 165 Hz).
        var sourceCaps = options.IsDmaBuf
            ? "capsfilter name=source_caps ! "
            : $"video/x-raw,max-framerate=(fraction)[0/1,{Math.Max(240, options.FramerateLimit)}/1] ! ";
        var copiesBuffers = options is { CopiesBuffers: true, IsDmaBuf: false };

        return $"pipewiresrc name=capture do-timestamp=true min-buffers=1 always-copy={(copiesBuffers ? "true" : "false")} keepalive-time=0 ! " +
               sourceCaps + DescribeOutput(options, copiesBuffers);
    }

    private static string DescribeOutput(PipeWireFeedOptions options, bool copiesBuffers)
    {
        // The diagnostic path ends immediately at fakesink: no mapping, conversion,
        // managed frame delivery or renderer can apply backpressure to the source.
        if (options.IsCaptureOnly)
            return "fakesink name=preview sync=false async=false enable-last-sample=false";

        const string sink = "appsink name=preview max-buffers=1 drop=true enable-last-sample=false " +
                            "wait-on-eos=false sync=false async=false processing-deadline=0";

        if (options.IsDmaBuf)
            return sink;

        // Without a source copy, keep no intermediate queue or last sample: each
        // retained buffer is one the compositor cannot use for the next screen update.
        var queue = copiesBuffers
            ? "queue max-size-buffers=1 max-size-bytes=0 max-size-time=0 leaky=downstream ! "
            : "";
        var threads = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
        return $"{queue}videoconvert n-threads={threads} ! {VideoFramePump.FrameCaps} ! {sink}";
    }

    private static string GetDmaBufCaps(bool isCaptureOnly)
    {
        var caps = VideoSourceFactory.DmaBufCaps()
            ?? throw new InvalidOperationException("DMA-BUF capture needs GPU format capabilities.");

        if (isCaptureOnly)
            return caps;

        if (!VideoSurfaceSupport.Supports(VideoSurfaceKinds.DmaBuf))
            throw new InvalidOperationException("The video presenter cannot import DMA-BUF frames.");

        return VideoSourceFactory.RgbDmaBufCaps()
            ?? throw new InvalidOperationException("No supported RGB DMA-BUF formats were advertised.");
    }

    private void ApplyDmaBufCaps(Bin capture, string caps)
    {
        using var filter = capture.GetByName("source_caps")
            ?? throw new InvalidOperationException("Missing DMA-BUF caps filter.");
        Global.UtilSetObjectArg(filter, "caps", caps);

        using var sink = capture.GetByName("preview")
            ?? throw new InvalidOperationException("Missing preview sink.");
        GstVideoNative.AcceptVideoMeta(sink);
        _logger.LogInformation("PipeWire DMA-BUF capture: GPU buffers only, no CPU readback; offered caps: {Caps}", caps);
    }

    private PadProbeReturn OnSourceBuffer(Pad pad, PadProbeInfo info)
    {
        Interlocked.Increment(ref _received);

        // With no frames delivered to us, the source itself has to report
        if (_options.IsCaptureOnly && _clock.Elapsed.TotalSeconds >= ReportSeconds)
        {
            var rate = Interlocked.Exchange(ref _received, 0) / _clock.Elapsed.TotalSeconds;
            using var caps = pad.GetCurrentCaps();
            var text = caps?.ToString() ?? "";
            _onRates(new PipeWireRates(rate, rate, text));
            _logger.LogInformation("PipeWire capture-only (fakesink): {Rate:F1} FPS; caps: {Caps}", rate, text);
            _clock.Restart();
        }

        return PadProbeReturn.Ok;
    }

    private void OnFrame(RawVideoFrame frame)
    {
        if (_options.IsDmaBuf && !VideoSurfaceSupport.Supports(VideoSurfaceKinds.DmaBuf))
            throw new InvalidOperationException(VideoSurfaceSupport.FailureReason ?? "OpenGL DMA-BUF import failed.");

        var started = Stopwatch.GetTimestamp();

        if (_pace.TryPass(started))
        {
            // Live capture uses the latest frame. A network jitter buffer
            // would pin the compositor's small DMA-BUF pool unnecessarily.
            _onFrame(_options.IsDmaBuf ? frame with { Timestamp = -1 } : frame);
            _presented++;
        }

        _handoffMs += Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        _delivered++;

        if (_clock.Elapsed.TotalSeconds >= ReportSeconds)
            Report();
    }

    private void Report()
    {
        var seconds = _clock.Elapsed.TotalSeconds;
        var received = Interlocked.Exchange(ref _received, 0);
        using var pad = _sink!.GetStaticPad("sink")
            ?? throw new InvalidOperationException("Missing preview sink pad.");
        using var caps = pad.GetCurrentCaps();
        var rates = new PipeWireRates(received / seconds, _delivered / seconds, caps?.ToString() ?? "");

        _onRates(rates);
        _logger.LogInformation("PipeWire source: {Source:F1} FPS; preview input: {Preview:F1} FPS; submitted to VideoView: {Submitted:F1} FPS; skipped before preview: {Skipped}; VideoView handoff: {Handoff:F2} ms/frame; caps: {Caps}",
            rates.Source, rates.Delivered, _presented / seconds, Math.Max(0, received - _delivered),
            _handoffMs / _delivered, rates.Caps);

        _handoffMs = 0;
        _delivered = 0;
        _presented = 0;
        _clock.Restart();
    }

    private void OnBusMessage(Message message)
    {
        var failure = GstFailure.From(message);

        if (failure.IsError)
            _onError(new InvalidOperationException(failure.ToString()));
        else
            _logger.LogWarning("PipeWire preview: {Failure}", failure);
    }
}
