using Client.Application.Ports;
using Client.Core.Media;
using Client.LibWebRTC.Transport;
using Xunit;

namespace Client.Application.Tests;

public sealed class IncomingVideoPauseTests
{
    private const uint Ssrc = 42;

    private readonly Receiver _receiver = new();
    private readonly List<Decoder> _decoders = [];
    private int _shown;

    private IncomingVideoStream Create(VideoPause pause = VideoPause.None) =>
        new(_receiver, Ssrc, () =>
            {
                var decoder = new Decoder();
                _decoders.Add(decoder);
                return decoder;
            },
            _ => Interlocked.Increment(ref _shown), _ => { }, exception => throw exception, pause);

    [Fact]
    public void AStreamNotDrawnIsStillDecoded()
    {
        using var stream = Create();
        _receiver.Deliver(isKeyFrame: true);

        stream.SetPause(VideoPause.Render);
        _receiver.Deliver();

        Assert.Equal(2, _decoders.Single().Pushed);
        Assert.Equal(1, _shown);

        stream.SetPause(VideoPause.None);
        _receiver.Deliver();

        Assert.Equal(2, _shown);
        Assert.Single(_decoders);
    }

    [Fact]
    public void AStreamNotDecodedLetsItsDecoderGoAndDropsThePictures()
    {
        using var stream = Create();
        _receiver.Deliver(isKeyFrame: true);

        stream.SetPause(VideoPause.Decode);
        _receiver.Deliver();
        _receiver.Deliver();

        var first = _decoders.Single();
        Assert.True(first.IsDisposed);
        Assert.Equal(1, first.Pushed);
    }

    [Fact]
    public void DecodingAgainStartsAtAKeyframeWithANewDecoder()
    {
        using var stream = Create();
        _receiver.Deliver(isKeyFrame: true);
        stream.SetPause(VideoPause.Decode);
        _receiver.Deliver();

        stream.SetPause(VideoPause.None);
        _receiver.Deliver();
        Assert.Single(_decoders);

        _receiver.Deliver(isKeyFrame: true);
        _receiver.Deliver();

        Assert.Equal(2, _decoders.Count);
        Assert.Equal(2, _decoders[1].Pushed);
        Assert.Equal(3, _shown);
    }

    [Fact]
    public void AKeyframeIsAskedForWhenNoneComesSoonAfterDecodingAgain()
    {
        using var stream = Create();
        _receiver.Deliver(isKeyFrame: true);
        stream.SetPause(VideoPause.Decode);
        _receiver.Deliver();
        var asked = _receiver.KeyFrameRequests;

        stream.SetPause(VideoPause.None);

        Assert.True(SpinWait.SpinUntil(() => _receiver.KeyFrameRequests > asked, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void AKeyframeThatComesOnItsOwnSparesTheRequest()
    {
        using var stream = Create();
        _receiver.Deliver(isKeyFrame: true);
        stream.SetPause(VideoPause.Decode);
        _receiver.Deliver();

        // The request of the first second may still be on its way
        Thread.Sleep(100);

        stream.SetPause(VideoPause.None);
        var asked = _receiver.KeyFrameRequests;
        _receiver.Deliver(isKeyFrame: true);
        Thread.Sleep(IncomingVideoStream.ResumeKeyFrameWait * 3);

        Assert.Equal(asked, _receiver.KeyFrameRequests);
    }

    [Fact]
    public void AStreamPausedBeforeItsFirstPictureMakesNoDecoder()
    {
        using var stream = Create(VideoPause.Decode);
        _receiver.Deliver(isKeyFrame: true);

        Assert.Empty(_decoders);
        Assert.Equal(VideoPause.Decode, stream.Pause);
    }

    [Fact]
    public void EveryPictureIsHandedOutEncoded_PausedOrNot()
    {
        var encoded = new List<bool>();
        using var stream = new IncomingVideoStream(_receiver, Ssrc, () => new Decoder(), _ => { }, _ => { },
            exception => throw exception, onPicture: frame => encoded.Add(frame.IsKeyFrame));

        _receiver.Deliver(isKeyFrame: true);
        stream.SetPause(VideoPause.Decode);
        _receiver.Deliver();

        Assert.Equal([true, false], encoded);
    }

    [Fact]
    public void AStreamNotDecodedMakesNoDecoder_UntilDecodingIsAskedFor()
    {
        var encoded = 0;
        using var stream = new IncomingVideoStream(_receiver, Ssrc, () =>
            {
                var decoder = new Decoder();
                _decoders.Add(decoder);
                return decoder;
            }, _ => Interlocked.Increment(ref _shown), _ => { }, exception => throw exception,
            onPicture: _ => encoded++, isDecoding: false);

        _receiver.Deliver(isKeyFrame: true);
        _receiver.Deliver();
        Assert.Empty(_decoders);
        Assert.Equal(2, encoded);

        stream.SetDecoding(true);
        _receiver.Deliver();
        Assert.Empty(_decoders);

        _receiver.Deliver(isKeyFrame: true);
        Assert.Single(_decoders);
        Assert.Equal(1, _shown);

        stream.SetDecoding(false);
        _receiver.Deliver();
        Assert.True(_decoders.Single().IsDisposed);
        Assert.Equal(5, encoded);
    }

    [Fact]
    public void AStreamWithoutADecoderIsStillHandedOutEncoded()
    {
        var encoded = 0;
        using var stream = new IncomingVideoStream(_receiver, Ssrc, () => null, _ => { }, _ => { },
            exception => throw exception, onPicture: _ => encoded++);

        _receiver.Deliver(isKeyFrame: true);
        _receiver.Deliver();

        Assert.Equal(2, encoded);
    }

    private sealed class Receiver : IEncodedVideoReceiver
    {
        private Action<EncodedVideoFrame>? _onFrame;
        private int _keyFrameRequests;

        public int KeyFrameRequests => Volatile.Read(ref _keyFrameRequests);

        public IDisposable Receive(uint ssrc, Action<EncodedVideoFrame> onFrame)
        {
            _onFrame = onFrame;
            return new Unsubscribe(() => _onFrame = null);
        }

        public void RequestKeyFrame(uint ssrc) => Interlocked.Increment(ref _keyFrameRequests);

        public void Deliver(bool isKeyFrame = false) =>
            _onFrame?.Invoke(new EncodedVideoFrame(IntPtr.Zero, 0, -1, isKeyFrame));

        private sealed class Unsubscribe(Action action) : IDisposable
        {
            public void Dispose() => action();
        }
    }

    private sealed class Decoder : IVideoDecoder
    {
        public event Action<RawVideoFrame>? FrameReady;
        public event Action<VideoDecoding>? DecodingChanged { add { } remove { } }
        public event Action? KeyFrameNeeded { add { } remove { } }

        public int Pushed { get; private set; }
        public bool IsDisposed { get; private set; }

        // Decodes at once, on the thread that pushes
        public void Push(EncodedVideoFrame frame)
        {
            if (IsDisposed)
                return;

            Pushed++;
            FrameReady?.Invoke(new RawVideoFrame(IntPtr.Zero, 2, 2, 2));
        }

        public void Dispose() => IsDisposed = true;
    }
}
