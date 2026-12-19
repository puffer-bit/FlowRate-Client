using System.Threading.Channels;
using Client.Application.Ports;
using Client.Core.Media;
using Client.Core.Settings;
using Shared.Enums.WebRTC;

namespace Client.LibWebRTC.Transport;

/// <summary>
/// Serializes a platform peer's commands and callbacks away from both the UI and the native threads.
/// Commands are accepted synchronously, but run on the worker; creation and disposal do too.
/// </summary>
public sealed class MediaPeerWorker : IMediaPeer
{
    private readonly Channel<Action<IMediaPeer>> _commands = Channel.CreateUnbounded<Action<IMediaPeer>>(
        new UnboundedChannelOptions { SingleReader = true, AllowSynchronousContinuations = false });
    private readonly IMediaPeerListener _listener;
    private int _isClosed;

    public MediaPeerWorker(Func<IMediaPeerListener, IMediaPeer> createPeer, IMediaPeerListener listener)
        : this(peerListener => Task.FromResult(createPeer(peerListener)), listener)
    {
    }

    public MediaPeerWorker(Func<IMediaPeerListener, Task<IMediaPeer>> createPeer, IMediaPeerListener listener)
    {
        _listener = listener;
        _ = Task.Run(() => RunAsync(createPeer));
    }

    private bool Enqueue(Action<IMediaPeer> command) =>
        Volatile.Read(ref _isClosed) == 0 && _commands.Writer.TryWrite(command);

    private async Task RunAsync(Func<IMediaPeerListener, Task<IMediaPeer>> createPeer)
    {
        IMediaPeer? peer = null;

        try
        {
            if (Volatile.Read(ref _isClosed) != 0)
                return;

            peer = await createPeer(new Listener(this)).ConfigureAwait(false);

            await foreach (var command in _commands.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                if (Volatile.Read(ref _isClosed) != 0)
                    break;

                command(peer);
            }
        }
        catch (Exception exception)
        {
            if (Volatile.Read(ref _isClosed) == 0)
            {
                try
                {
                    _listener.OnFailed(exception.Message);
                    _listener.OnConnectionChanged(WebRTCConnectionState.Failed);
                }
                catch (Exception)
                {
                    // A subscriber must not prevent the native peer from being released.
                }
            }
        }
        finally
        {
            Interlocked.Exchange(ref _isClosed, 1);
            _commands.Writer.TryComplete();

            try
            {
                peer?.Dispose();
            }
            catch (Exception)
            {
                // Disposal runs off the caller's thread and must not fault an unobserved task.
            }

            // Release descriptions and callbacks left queued by a concurrent close.
            while (_commands.Reader.TryRead(out _)) { }
        }
    }

    public void Negotiate(string offer, IReadOnlyList<SendSection> sends)
    {
        var copy = sends.ToArray();
        Enqueue(peer => peer.Negotiate(offer, copy));
    }

    public void Offer(IReadOnlyList<SendSection> sends)
    {
        var copy = sends.ToArray();
        Enqueue(peer => peer.Offer(copy));
    }

    public void Answer(string answer) => Enqueue(peer => peer.Answer(answer));

    /// <summary>
    /// Makes the pictures the platform captures and encodes itself, as the camera of a phone. Called at
    /// once on the caller's thread: such a capture needs nothing of the peer that is not made yet.
    /// </summary>
    public Func<VideoInput, ScreenShareSettings, VideoCodec, IPeerVideoCapture?>? VideoCaptures { get; init; }

    public IPeerVideoCapture? CreateVideoCapture(VideoInput input, ScreenShareSettings settings, VideoCodec codec) =>
        Volatile.Read(ref _isClosed) == 0 ? VideoCaptures?.Invoke(input, settings, codec) : null;

    /// <summary>
    /// Makes the sounds the platform captures and sends itself, as the one a browser shares with a screen.
    /// Called at once on the caller's thread, as <see cref="VideoCaptures"/>.
    /// </summary>
    public Func<AudioInput, IPeerAudioCapture?>? AudioCaptures { get; init; }

    public IPeerAudioCapture? CreateAudioCapture(AudioInput input) =>
        Volatile.Read(ref _isClosed) == 0 ? AudioCaptures?.Invoke(input) : null;

    public void SetMicrophoneEnabled(bool isEnabled) => Enqueue(peer => peer.SetMicrophoneEnabled(isEnabled));

    // This worker is for platforms where device selection is system-owned. A failure after a
    // command was accepted is reported through the listener, not by blocking the caller.
    public bool SetMicrophone(AudioInput input, NoiseSuppressionLevel noiseSuppression, bool isEchoCancellationEnabled,
        bool isAutoGainControlEnabled) =>
        Enqueue(peer =>
        {
            if (!peer.SetMicrophone(input, noiseSuppression, isEchoCancellationEnabled, isAutoGainControlEnabled))
                throw new InvalidOperationException("The microphone could not be configured.");
        });

    public void SetMicrophoneVolume(double volume) => Enqueue(peer => peer.SetMicrophoneVolume(volume));
    public void StopMicrophone() => Enqueue(peer => peer.StopMicrophone());
    public void SetVoiceGate(VoiceGateOptions? voiceGate) => Enqueue(peer => peer.SetVoiceGate(voiceGate));
    public void SetVolume(string mid, double volume) => Enqueue(peer => peer.SetVolume(mid, volume));
    public void SetJitterBuffer(string mid, int minDelayMs) => Enqueue(peer => peer.SetJitterBuffer(mid, minDelayMs));
    public void ReceiveVideo(string mid, PeerVideoReceive? receive) => Enqueue(peer => peer.ReceiveVideo(mid, receive));
    public void RequestStats(bool isDetailed) => Enqueue(peer => peer.RequestStats(isDetailed));

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isClosed, 1) == 0)
            _commands.Writer.TryComplete();
    }

    private sealed class Listener(MediaPeerWorker owner) : IMediaPeerListener
    {
        // Never enter application code from a native callback: a caller may be waiting for that
        // very native thread while holding a lock the callback needs.
        public void OnConnectionChanged(WebRTCConnectionState state) =>
            owner.Enqueue(_ => owner._listener.OnConnectionChanged(state));
        public void OnNegotiated(string localSdp) => owner.Enqueue(_ => owner._listener.OnNegotiated(localSdp));
        public void OnOffered(string localSdp) => owner.Enqueue(_ => owner._listener.OnOffered(localSdp));
        public void OnFailed(string error) => owner.Enqueue(_ => owner._listener.OnFailed(error));
        public void OnStats(TransportStats stats) => owner.Enqueue(_ => owner._listener.OnStats(stats));

        public void OnVideoSurface(string mid, string inbound, IVideoSurface? surface) =>
            owner.Enqueue(_ => owner._listener.OnVideoSurface(mid, inbound, surface));

        public void OnVideoDecoding(string mid, string inbound, VideoDecoding decoding) =>
            owner.Enqueue(_ => owner._listener.OnVideoDecoding(mid, inbound, decoding));

        // The only call passed on at once: the picture is valid during it alone. Its receivers only
        // queue it for drawing, and never wait for the peer
        public void OnVideoFrame(string mid, RawVideoFrame frame)
        {
            if (Volatile.Read(ref owner._isClosed) == 0)
                owner._listener.OnVideoFrame(mid, frame);
        }
    }
}
