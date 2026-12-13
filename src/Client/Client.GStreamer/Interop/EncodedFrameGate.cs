using System.Diagnostics;
using Client.Core.Media;
using Gst;

namespace Client.GStreamer.Interop;

/// <summary>
/// Pushes encoded frames into a leaky appsrc without letting it drop one on its own. A frame the
/// appsrc drops leaves no gap in the RTP sequence numbers or the stream of the decoder, so nothing
/// would ask for a keyframe, and the picture would stay broken until the encoder sends one by itself.
/// Here a full appsrc drops the frames up to the next keyframe instead, and the caller asks for it.
/// </summary>
/// <remarks>Not thread-safe: the frames of one appsrc come from one thread, or under a lock.</remarks>
public sealed class EncodedFrameGate(Element appsrc, ulong maxFrames, ulong maxBytes = 0, ulong maxTime = 0)
{
    private const string LevelProperty = "current-level-buffers";

    // A keyframe the encoder sends at once would find the appsrc still full, be dropped and ask for
    // the next one: the encoder would make nothing but keyframes, and the log say so each time
    private static readonly TimeSpan RequestInterval = TimeSpan.FromSeconds(1);

    private bool _isWaitingForKeyFrame;
    private long _lastRequest = -1;

    /// <summary>The frames dropped so far, without the ones before the first keyframe of a new decoder.</summary>
    public long Dropped { get; private set; }

    /// <summary>The frames that waited in the appsrc at the last push.</summary>
    public int Queued { get; private set; }

    /// <summary>The frames are dropped for a new decoder that needs a keyframe, not because the appsrc is full.</summary>
    public bool IsStarting { get; private set; }

    // The most and the fewest that waited since they were taken
    private int _maxQueued;
    private int _minQueued = int.MaxValue;

    /// <summary>The fewest frames that waited at a push since the previous call; 0 without a push.</summary>
    public int TakeMinQueued()
    {
        var min = _minQueued;
        _minQueued = int.MaxValue;
        return min == int.MaxValue ? 0 : min;
    }

    public int TakeMaxQueued()
    {
        var max = _maxQueued;
        _maxQueued = Queued;
        return max;
    }

    /// <summary>
    /// Drops the frames up to the next keyframe, as after a new decoder, whose caller asks for the
    /// keyframe itself.
    /// </summary>
    public void WaitForKeyFrame()
    {
        _isWaitingForKeyFrame = true;
        IsStarting = true;
        _lastRequest = Stopwatch.GetTimestamp();
    }

    /// <returns>
    /// True when the caller should ask for a keyframe: at the start of a gap, and again at most
    /// once a second while it lasts.
    /// </returns>
    public bool Push(EncodedVideoFrame frame)
    {
        if (_isWaitingForKeyFrame && !frame.IsKeyFrame)
            return Drop();

        IsStarting = false;

        // Without room the keyframe would only push out the frames before it, and the appsrc would
        // still be full for the ones after it
        var level = GstNative.GetUInt64(appsrc.Handle, LevelProperty);
        Queued = (int)Math.Min(level, int.MaxValue);
        _maxQueued = Math.Max(_maxQueued, Queued);
        _minQueued = Math.Min(_minQueued, Queued);

        // Check every enabled limit here, rather than letting appsrc silently discard a reference
        // frame. Permit a single oversized keyframe when empty so recovery remains possible.
        var bytesFull = maxBytes > 0 && level > 0 &&
            GstNative.GetUInt64(appsrc.Handle, "current-level-bytes") + (ulong)frame.Length > maxBytes;
        var timeFull = maxTime > 0 && level > 0 &&
            GstNative.GetUInt64(appsrc.Handle, "current-level-time") >= maxTime;
        if (level >= maxFrames || bytesFull || timeFull)
        {
            _isWaitingForKeyFrame = true;
            return Drop();
        }

        _isWaitingForKeyFrame = false;
        if (!GstEncodedNative.Push(appsrc, frame))
        {
            _isWaitingForKeyFrame = true;
            return Drop();
        }
        return false;
    }

    private bool Drop()
    {
        if (!IsStarting)
            Dropped++;

        if (_lastRequest >= 0 && Stopwatch.GetElapsedTime(_lastRequest) < RequestInterval)
            return false;

        _lastRequest = Stopwatch.GetTimestamp();
        return true;
    }
}
