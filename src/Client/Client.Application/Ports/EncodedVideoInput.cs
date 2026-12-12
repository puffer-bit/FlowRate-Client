using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Client.Core.Media;

namespace Client.Application.Ports;

/// <summary>
/// What an <see cref="EncodedVideoInput"/> is to send now, told by <see cref="EncodedVideoInput.Started"/>.
/// </summary>
/// <param name="Codec">
/// The codec the session takes the picture in: <see cref="VideoCodec.H264"/> as an Annex B access unit with its
/// parameter sets before every keyframe, <see cref="VideoCodec.VP8"/> as a whole frame, <see cref="VideoCodec.AV1"/>
/// as a temporal unit of OBUs.
/// </param>
/// <param name="MaxHeight">The height the picture should not go above, from the settings it was started with.</param>
/// <param name="Framerate">Pictures a second, from the settings.</param>
/// <param name="BitrateKbps">The bitrate to encode at until <see cref="EncodedVideoInput.BitrateChanged"/> says otherwise.</param>
public sealed record EncodedVideoFormat(VideoCodec Codec, int MaxHeight, int Framerate, int BitrateKbps);

/// <summary>
/// Pictures the host encodes itself, with ffmpeg or any encoder, shown as a screen or as a camera: they go out as
/// they are written, nothing decodes or encodes them again. The session decides the codec: start the encoder on
/// <see cref="Started"/>, in <see cref="EncodedVideoFormat.Codec"/>, and stop it on <see cref="Stopped"/>.
/// </summary>
/// <remarks>
/// <see cref="Started"/> comes again after a reconnect, or when the media settings of the session change: the codec
/// may be another one then. The first picture after it has to be a keyframe; the ones before are dropped. Answer
/// <see cref="KeyFrameRequested"/> with a keyframe soon, a viewer who joined sees nothing until then, and follow
/// <see cref="BitrateChanged"/>, or the pictures wait in the queue of the network. One input feeds one screen or
/// one camera.
/// </remarks>
public sealed record EncodedVideoInput : VideoInput
{
    private readonly Lock _lock = new();
    private EncodedVideoCapture? _capture;

    /// <summary>What is sent now, or null while nothing is.</summary>
    public EncodedVideoFormat? Format
    {
        get
        {
            lock (_lock)
                return _capture?.Format;
        }
    }

    /// <summary>A screen or a camera started sending the input: encode in this format from a keyframe on.</summary>
    public event Action<EncodedVideoFormat>? Started;

    /// <summary>Nothing sends the input any more: what is written is dropped until <see cref="Started"/>.</summary>
    public event Action? Stopped;

    /// <summary>
    /// Make the next picture a keyframe: a viewer joined or lost pictures. Requests come in bursts, so one while a
    /// keyframe is awaited is left out.
    /// </summary>
    public event Action? KeyFrameRequested;

    /// <summary>The bitrate the network takes now, in kbit/s; never above the one of the settings.</summary>
    public event Action<int>? BitrateChanged;

    /// <summary>
    /// Sends one encoded picture at once. Any thread, one at a time; the bytes are copied.
    /// </summary>
    /// <returns>
    /// False when it was dropped: nothing sends the input, or a keyframe is awaited after <see cref="Started"/>.
    /// </returns>
    public bool WriteFrame(ReadOnlySpan<byte> frame, bool isKeyFrame)
    {
        EncodedVideoCapture? capture;

        lock (_lock)
            capture = _capture;

        return capture != null && capture.Push(frame, isKeyFrame);
    }

    /// <summary>
    /// The capture of a transport that sends the input in <paramref name="codec"/>. Called by the transport; not
    /// by the host.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public IScreenCapture CreateCapture(VideoCodec codec, ScreenShareSettings settings) =>
        new EncodedVideoCapture(this, new EncodedVideoFormat(codec, settings.ScaleHeight, settings.Framerate,
            settings.EffectiveBitrateKbps));

    // The newest capture takes the input over: a replaced screen starts the new one before it stops the old one
    private void Attach(EncodedVideoCapture capture)
    {
        lock (_lock)
            _capture = capture;

        Started?.Invoke(capture.Format);
    }

    private void Detach(EncodedVideoCapture capture)
    {
        lock (_lock)
        {
            if (_capture != capture)
                return;

            _capture = null;
        }

        Stopped?.Invoke();
    }

    private bool IsCurrent(EncodedVideoCapture capture)
    {
        lock (_lock)
            return _capture == capture;
    }

    private sealed class EncodedVideoCapture(EncodedVideoInput input, EncodedVideoFormat format) : IScreenCapture
    {
        // A keyframe that was asked for and never came is asked for again after this
        private static readonly TimeSpan KeyFrameWait = TimeSpan.FromSeconds(1);

        // Pushes and the end of the capture take turns: libwebrtc lets go of its source right after Dispose
        private readonly Lock _pushLock = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private byte[] _buffer = [];
        private bool _isStarted;
        private bool _isDisposed;
        private bool _isAwaitingKeyFrame = true;
        private long _keyFrameAskedAt = long.MinValue;

        public EncodedVideoFormat Format => format;

        public string Description => $"pictures encoded by the host in {format.Codec}";

        public event Action<Exception>? Failed
        {
            add { }
            remove { }
        }

        // Nothing is decoded here to show
        public event Action<RawVideoFrame>? PreviewFrameReady
        {
            add { }
            remove { }
        }

        public event Action<EncodedVideoFrame>? EncodedFrameReady;

        public bool Start()
        {
            lock (_pushLock)
            {
                if (_isStarted || _isDisposed)
                    return false;

                _isStarted = true;
            }

            input.Attach(this);
            return true;
        }

        public bool Push(ReadOnlySpan<byte> frame, bool isKeyFrame)
        {
            if (frame.IsEmpty)
                return false;

            lock (_pushLock)
            {
                if (!_isStarted || _isDisposed || (_isAwaitingKeyFrame && !isKeyFrame))
                    return false;

                if (isKeyFrame)
                {
                    _isAwaitingKeyFrame = false;
                    _keyFrameAskedAt = long.MinValue;
                }

                // Pinned, so libwebrtc reads it where it is during the call
                if (_buffer.Length < frame.Length)
                    _buffer = GC.AllocateUninitializedArray<byte>(Math.Max(frame.Length, _buffer.Length * 2), pinned: true);

                frame.CopyTo(_buffer);
                var data = Marshal.UnsafeAddrOfPinnedArrayElement(_buffer, 0);
                var timestamp = (long)(_clock.Elapsed.TotalMilliseconds * 1_000_000);
                EncodedFrameReady?.Invoke(new EncodedVideoFrame(data, frame.Length, timestamp, isKeyFrame));
                return true;
            }
        }

        public void RequestKeyFrame(bool isUrgent = false)
        {
            var now = _clock.ElapsedTicks;

            lock (_pushLock)
            {
                if (_isDisposed || (!isUrgent && _keyFrameAskedAt != long.MinValue &&
                                    TimeSpan.FromTicks((now - _keyFrameAskedAt) * TimeSpan.TicksPerSecond / Stopwatch.Frequency) < KeyFrameWait))
                    return;

                _keyFrameAskedAt = now;
            }

            if (input.IsCurrent(this))
                input.KeyFrameRequested?.Invoke();
        }

        public void SetBitrate(int kbps)
        {
            if (input.IsCurrent(this))
                input.BitrateChanged?.Invoke(kbps);
        }

        public void SetPreviewShown(bool isShown)
        {
        }

        public void SetPreviewHeight(int height)
        {
        }

        public void Dispose()
        {
            lock (_pushLock)
            {
                if (_isDisposed)
                    return;

                _isDisposed = true;
            }

            input.Detach(this);
        }
    }
}
