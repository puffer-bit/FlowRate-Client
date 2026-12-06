using Client.Application.Ports;
using Client.Core.Media;

namespace Client.LibWebRTC.Transport;

/// <summary>
/// One video stream we receive: its pictures, as libwebrtc hands them out encoded, go to a decoder,
/// and the keyframes the decoder asks for back to the sender.
/// </summary>
/// <remarks>
/// The decoder is made with the first picture, on the thread that delivers them: nothing is decoded
/// before libwebrtc has a keyframe of the stream. Until then a keyframe is asked for every second:
/// libwebrtc does not ask by itself, and a viewer who joined would wait for the encoder to make one.
/// <para>
/// A stream nobody sees is paused (<see cref="SetPause"/>): with <see cref="VideoPause.Render"/> its
/// pictures are decoded and dropped, with <see cref="VideoPause.Decode"/> they are dropped before the
/// decoder, which is let go. Coming back from the latter waits for a keyframe: one that comes on its
/// own within <see cref="ResumeKeyFrameWait"/> spares the sender a request, which would make a keyframe
/// for everyone who watches.
/// </para>
/// </remarks>
internal sealed class IncomingVideoStream : IDisposable
{
    private readonly IEncodedVideoReceiver _receiver;
    private readonly uint _ssrc;
    private readonly Func<IVideoDecoder?> _createDecoder;
    private readonly Action<RawVideoFrame> _onFrame;
    private readonly Action<VideoDecoding> _onDecoding;
    private readonly Action<Exception> _onError;
    private readonly Action<EncodedVideoFrame>? _onPicture;
    private readonly IDisposable _subscription;
    private readonly Lock _lock = new();
    private IVideoDecoder? _decoder;
    private bool _isDecoderMissing;
    private bool _isDisposed;

    private static readonly TimeSpan KeyFrameInterval = TimeSpan.FromSeconds(1);

    /// <summary>How long a stream that is decoded again waits for a keyframe before it asks for one.</summary>
    internal static readonly TimeSpan ResumeKeyFrameWait = TimeSpan.FromMilliseconds(200);

    private readonly Timer _keyFrameTimer;

    // The timer asks for keyframes: before the first picture, and after the decoder was let go
    private int _isKeyFrameTimerArmed = 1;

    // On the thread that delivers the pictures: the decoder was let go, and the next one starts at a keyframe
    private bool _isAwaitingKeyFrame;

    private volatile VideoPause _pause;

    // Off for a host that takes the pictures encoded only: they are then dropped before the decoder, as when paused
    private volatile bool _isDecoding;

    /// <param name="createDecoder">Makes the decoder, or gives null when there is none for the stream.</param>
    /// <param name="onFrame">Receives the decoded pictures, on a thread of the decoder.</param>
    /// <param name="onDecoding">Receives how the decoder decodes, on a thread of the decoder.</param>
    /// <param name="onError">Receives a failure to hand a picture over, on the thread that delivers them.</param>
    /// <param name="pause">How far the stream is paused from the start.</param>
    /// <param name="onPicture">
    /// Receives every encoded picture before the decoder, paused or not, on the thread that delivers them.
    /// </param>
    /// <param name="isDecoding">Whether the pictures are decoded from the start.</param>
    public IncomingVideoStream(IEncodedVideoReceiver receiver, uint ssrc, Func<IVideoDecoder?> createDecoder,
        Action<RawVideoFrame> onFrame, Action<VideoDecoding> onDecoding, Action<Exception> onError,
        VideoPause pause = VideoPause.None, Action<EncodedVideoFrame>? onPicture = null, bool isDecoding = true)
    {
        _onPicture = onPicture;
        _isDecoding = isDecoding;
        _receiver = receiver;
        _ssrc = ssrc;
        _createDecoder = createDecoder;
        _onFrame = onFrame;
        _onDecoding = onDecoding;
        _onError = onError;
        _pause = pause;
        _keyFrameTimer = new Timer(_ => RequestKeyFrame(), null, TimeSpan.Zero, KeyFrameInterval);
        _subscription = receiver.Receive(ssrc, OnPicture);
    }

    /// <summary>How far the stream is paused now.</summary>
    public VideoPause Pause => _pause;

    /// <summary>
    /// Pauses the stream or brings it back. Any thread; the decoder is let go with the next picture, on
    /// the thread that delivers them.
    /// </summary>
    public void SetPause(VideoPause pause)
    {
        var previous = _pause;

        if (previous == pause)
            return;

        _pause = pause;

        // The decoder may have been let go meanwhile; a picture decoded before that stops the requests
        if (previous == VideoPause.Decode && _isDecoding)
            ArmKeyFrameTimer(ResumeKeyFrameWait);
    }

    /// <summary>
    /// Decodes the pictures, or drops them before the decoder, which is let go with the next picture. Any thread.
    /// </summary>
    public void SetDecoding(bool isDecoding)
    {
        if (_isDecoding == isDecoding)
            return;

        _isDecoding = isDecoding;

        // As when a pause ends: whatever decodes next starts at a keyframe
        if (isDecoding && _pause != VideoPause.Decode)
            ArmKeyFrameTimer(ResumeKeyFrameWait);
    }

    /// <summary>Asks the sender for a keyframe. Any thread.</summary>
    public void RequestKeyFrameNow() => RequestKeyFrame();

    // On the thread of libwebrtc that delivers the pictures of the stream
    private void OnPicture(EncodedVideoFrame frame)
    {
        try
        {
            _onPicture?.Invoke(frame);
        }
        catch (Exception exception)
        {
            _onError(exception);
        }

        try
        {
            if (_pause == VideoPause.Decode || !_isDecoding)
            {
                // Once a picture is dropped, whatever decodes next has to start at a keyframe; none is asked
                // for while nobody sees the stream
                _isAwaitingKeyFrame = true;
                DisarmKeyFrameTimer();
                ReleaseDecoder();
                return;
            }

            if (_isAwaitingKeyFrame)
            {
                // A decoder made anew cannot start in the middle of the stream
                if (!frame.IsKeyFrame)
                    return;

                _isAwaitingKeyFrame = false;
            }

            DisarmKeyFrameTimer();
            EnsureDecoder()?.Push(frame);
        }
        catch (Exception exception)
        {
            _onError(exception);
        }
    }

    // On a thread of the decoder
    private void OnDecoded(RawVideoFrame frame)
    {
        if (_pause == VideoPause.None)
            _onFrame(frame);
    }

    private IVideoDecoder? EnsureDecoder()
    {
        if (_decoder != null || _isDecoderMissing)
            return _decoder;

        var decoder = _createDecoder();

        if (decoder == null)
        {
            // The pictures are dropped from now on
            _isDecoderMissing = true;
            return null;
        }

        decoder.FrameReady += OnDecoded;
        decoder.DecodingChanged += _onDecoding;
        decoder.KeyFrameNeeded += RequestKeyFrame;

        lock (_lock)
        {
            if (_isDisposed)
            {
                Detach(decoder);
                decoder.Dispose();
                return null;
            }

            _decoder = decoder;
        }

        return decoder;
    }

    // On the thread that delivers the pictures, so none is being pushed into the decoder meanwhile
    private void ReleaseDecoder()
    {
        IVideoDecoder? decoder;

        lock (_lock)
        {
            // Dispose stops it
            if (_isDisposed)
                return;

            decoder = _decoder;
            _decoder = null;
        }

        if (decoder == null)
            return;

        Detach(decoder);
        decoder.Dispose();
    }

    private void Detach(IVideoDecoder decoder)
    {
        decoder.FrameReady -= OnDecoded;
        decoder.DecodingChanged -= _onDecoding;
        decoder.KeyFrameNeeded -= RequestKeyFrame;
    }

    private void ArmKeyFrameTimer(TimeSpan dueTime)
    {
        lock (_lock)
        {
            if (_isDisposed)
                return;

            Volatile.Write(ref _isKeyFrameTimerArmed, 1);
            _keyFrameTimer.Change(dueTime, KeyFrameInterval);
        }
    }

    private void DisarmKeyFrameTimer()
    {
        if (Interlocked.Exchange(ref _isKeyFrameTimerArmed, 0) == 0)
            return;

        lock (_lock)
        {
            if (!_isDisposed)
                _keyFrameTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    // On a thread of the decoder or of the timer; libwebrtc asks the sender with a PLI
    private void RequestKeyFrame()
    {
        lock (_lock)
        {
            if (!_isDisposed)
                _receiver.RequestKeyFrame(_ssrc);
        }
    }

    /// <summary>What the decoder did since the previous call; null before it was made, or while it is let go.</summary>
    public DecoderPerf? TakePerf()
    {
        IVideoDecoder? decoder;

        lock (_lock)
            decoder = _isDisposed ? null : _decoder;

        return decoder?.TakePerf();
    }

    /// <summary>Stops taking pictures, then the decoder.</summary>
    public void Dispose()
    {
        IVideoDecoder? decoder;

        lock (_lock)
        {
            if (_isDisposed)
                return;

            _isDisposed = true;
            decoder = _decoder;
        }

        _keyFrameTimer.Dispose();
        _subscription.Dispose();

        // A picture still being pushed finds the decoder stopped, which drops it
        if (decoder != null)
        {
            Detach(decoder);
            decoder.Dispose();
        }
    }
}
