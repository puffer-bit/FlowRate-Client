namespace Client.Core.Media;

/// <summary>How an encoder of this device coped with a screen share, kept for the advice of the next one.</summary>
/// <param name="Encoder">The element that encoded, such as <c>vaav1enc</c>.</param>
/// <param name="MissedShare">The share of the captured pictures it had no time for, from 0 to 1.</param>
public sealed record EncoderRun(string Encoder, int Height, int Framerate, double MissedShare)
{
    // The viewers see fewer frames than this missing as a stutter
    private const double SlowShare = 0.1;

    public bool KeptUp => MissedShare <= SlowShare;

    /// <summary>The height of a share as its runs are told apart by: a picture is never scaled up.</summary>
    public static int HeightOf(ScreenShareSettings settings) =>
        Math.Min(settings.ExpectedHeight, settings.SourceHeight ?? int.MaxValue);

    /// <summary>
    /// What is known of an encoder for a share: the run of the same size and rate; without one, a heavier share it
    /// kept up with or a lighter one it did not. Null when neither tells.
    /// </summary>
    public static EncoderRun? Find(IReadOnlyList<EncoderRun> runs, string encoder, int height, int framerate)
    {
        var own = runs.Where(run => run.Encoder == encoder).ToList();

        return own.Find(run => run.Height == height && run.Framerate == framerate)
               ?? own.Find(run => run.KeptUp && run.Height >= height && run.Framerate >= framerate)
               ?? own.Find(run => !run.KeptUp && run.Height <= height && run.Framerate <= framerate);
    }
}

/// <summary>Adds up the windows of one screen share into an <see cref="EncoderRun"/>.</summary>
/// <remarks>Not thread-safe.</remarks>
public sealed class EncoderRunMeter(int height, int framerate)
{
    // The encoder and the estimate of the bandwidth settle in the first windows
    private static readonly TimeSpan Settling = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MinMeasured = TimeSpan.FromSeconds(30);

    // A still screen gives few pictures (PipeWire), which tell nothing of the full rate
    private const double FullRateShare = 0.8;

    private string? _encoder;
    private TimeSpan _seen;
    private TimeSpan _measured;
    private double _captured;
    private double _missed;

    public void Add(EncoderPerf perf, TimeSpan window)
    {
        if (perf.Element != _encoder)
        {
            _encoder = perf.Element;
            _seen = _measured = TimeSpan.Zero;
            _captured = _missed = 0;
        }

        _seen += window;

        if (_seen <= Settling || perf.InputPerSecond <= 0 || perf.CapturedPerSecond < framerate * FullRateShare)
            return;

        var captured = perf.CapturedPerSecond * window.TotalSeconds;
        _measured += window;
        _captured += captured;
        _missed += captured * perf.MissedShare;
    }

    /// <summary>The run so far, or null while too little of it was measured to tell anything.</summary>
    public EncoderRun? Run => _encoder != null && _measured >= MinMeasured
        ? new EncoderRun(_encoder, height, framerate, _missed / _captured)
        : null;
}
