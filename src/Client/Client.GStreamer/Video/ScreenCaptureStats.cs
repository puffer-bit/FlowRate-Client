using System.Diagnostics;
using Client.Core.Media;
using Client.GStreamer.Interop;

namespace Client.GStreamer.Video;

/// <summary>
/// What a capture and its encoder do, for the statistics the transport takes every window.
/// </summary>
internal sealed class ScreenCaptureStats : IDisposable
{
    private readonly ScreenEncodingBranch.Result _branch;
    private readonly GstCodecTimer? _encoderTimer;
    private readonly GstBufferCounter? _captureCounter;
    private readonly Func<double> _sourceRate;

    // Fed by the thread of the encoded frames, taken by the transport
    private readonly Lock _lock = new();
    private long _taken = Stopwatch.GetTimestamp();
    private long _bytes;
    private int _frames;
    private int _keyFrames;
    private long _keyFrameBytes;
    private int _maxKeyFrameBytes;

    /// <param name="sourceRate">What the compositor hands out a second, or NaN.</param>
    public ScreenCaptureStats(ScreenEncodingBranch.Result branch, Func<double> sourceRate)
    {
        _branch = branch;
        _sourceRate = sourceRate;

        using var encoder = branch.Bin.GetByName(ScreenEncodingBranch.EncoderName);
        _encoderTimer = encoder == null ? null : GstCodecTimer.Attach(encoder);

        using var split = branch.Bin.GetByName(ScreenEncodingBranch.SplitName);
        _captureCounter = split == null ? null : GstBufferCounter.Attach(split, "sink");
    }

    public void Count(EncodedVideoFrame frame)
    {
        lock (_lock)
        {
            _bytes += frame.Length;

            if (!frame.IsKeyFrame)
            {
                _frames++;
                return;
            }

            _keyFrames++;
            _keyFrameBytes += frame.Length;
            _maxKeyFrameBytes = Math.Max(_maxKeyFrameBytes, frame.Length);
        }
    }

    /// <param name="limited">The frames left out before the encoder since the previous take.</param>
    /// <returns>What was done since the previous take.</returns>
    public EncoderPerf? Take(int targetKbps, long limited)
    {
        lock (_lock)
        {
            var now = Stopwatch.GetTimestamp();
            var seconds = Stopwatch.GetElapsedTime(_taken, now).TotalSeconds;

            if (seconds <= 0)
                return null;

            var captured = _captureCounter?.Take() ?? 0;
            var (input, output, durations) = _encoderTimer?.Take() ?? (0, _frames + _keyFrames, default);

            var perf = new EncoderPerf(_branch.Encoder.Factory, _branch.Scaler, captured / seconds, input / seconds,
                output / seconds, durations, _bytes * 8 / 1000.0 / seconds, targetKbps, _keyFrames, _maxKeyFrameBytes,
                _frames > 0 ? (int)((_bytes - _keyFrameBytes) / _frames) : 0)
            {
                SourcePerSecond = _sourceRate() is var rate && !double.IsNaN(rate) ? rate : null,
                LimitedPerSecond = limited / seconds
            };

            _taken = now;
            (_bytes, _frames, _keyFrames, _keyFrameBytes, _maxKeyFrameBytes) = (0, 0, 0, 0, 0);

            return perf;
        }
    }

    public void Dispose() => _encoderTimer?.Dispose();
}
