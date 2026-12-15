using System.Runtime.InteropServices;
using Client.Application.Ports;
using Client.Core.Settings;
using Client.LibWebRTC.Transport;
using Shared.Enums.WebRTC;

namespace Client.LibWebRTC.Native;

/// <summary>
/// The desktop peer over flowrate_webrtc. GStreamer captures and processes its microphone; decoded
/// playback is pulled through the runtime's external audio device. Screens use encoded sources.
/// </summary>
internal sealed unsafe class NativeMediaPeer : IMediaPeer
{
    private readonly LibWebRTCRuntime _runtime;
    private readonly IMediaPeerListener _listener;
    private readonly Lock _lock = new();
    private readonly GCHandle _self;
    private readonly nint _peer;

    // The calls into the peer that run now, outside the lock: one of them may wait for the
    // signaling thread, whose callback may wait for a lock of the transport. The peer is destroyed
    // once the last of them returns
    private int _calls;
    private volatile bool _isClosed;

    private readonly Lock _mediaLock = new();
    private IProcessedMicrophone? _microphone;
    private (AudioInput Input, NoiseSuppressionLevel Suppression, bool Echo, bool Gain)? _settings;
    private VoiceGateOptions? _voiceGate;
    private double _volume = 1;
    private long _gateSummaryTaken = Environment.TickCount64;

    public NativeMediaPeer(LibWebRTCRuntime runtime, IMediaPeerListener listener)
    {
        _runtime = runtime;
        _listener = listener;
        _self = GCHandle.Alloc(this);

        var callbacks = new NativeMethods.PeerCallbacks
        {
            State = &OnState,
            Negotiated = &OnNegotiated,
            Failed = &OnFailed,
            Stats = &OnStats,
            Offered = &OnOffered
        };

        // libwebrtc copies the callbacks, so they may live on the stack
        _peer = runtime.CreatePeer(&callbacks, GCHandle.ToIntPtr(_self));

        if (_peer == 0)
        {
            _self.Free();
            throw new InvalidOperationException("libwebrtc did not create a peer connection");
        }
        runtime.Audio.Failed += OnAudioFailed;
    }

    private void OnAudioFailed(string error)
    {
        if (_isClosed)
            return;
        _listener.OnFailed(error);
        _listener.OnConnectionChanged(WebRTCConnectionState.Failed);
    }

    public void Negotiate(string offer, IReadOnlyList<SendSection> sends) =>
        WithSections(sends, (sections, count) => Run(peer => NativeMethods.PeerNegotiate(peer, offer, (NativeMethods.SendSection*)sections, count)));

    public void Offer(IReadOnlyList<SendSection> sends) =>
        WithSections(sends, (sections, count) => Run(peer => NativeMethods.PeerOffer(peer, (NativeMethods.SendSection*)sections, count)));

    public void Answer(string answer) => Run(peer => NativeMethods.PeerAnswer(peer, answer));

    /// <summary>
    /// Passes the sections we send in to a call, holding their sources: a source disposed in the meantime
    /// leaves its section empty until the next round.
    /// </summary>
    private static void WithSections(IReadOnlyList<SendSection> sends, Action<nint, int> call)
    {
        var mids = sends.Select(send => send.Mid != null ? Marshal.StringToCoTaskMemUTF8(send.Mid) : 0).ToArray();
        var videoSources = sends.Select(send => send.Video as NativeVideoSource).ToArray();
        var audioSources = sends.Select(send => send.Audio as NativeAudioSource).ToArray();
        var videos = videoSources.Select(source => source?.Acquire() ?? 0).ToArray();
        var audios = audioSources.Select(source => source?.Acquire() ?? 0).ToArray();

        try
        {
            var sections = new NativeMethods.SendSection[sends.Count];

            for (var index = 0; index < sections.Length; index++)
            {
                sections[index] = new NativeMethods.SendSection
                {
                    Mid = (byte*)mids[index],
                    Kind = sends[index].Kind == "video" ? 1 : 0,
                    Video = videos[index],
                    Audio = audios[index]
                };
            }

            fixed (NativeMethods.SendSection* sectionPointers = sections)
                call((nint)sectionPointers, sections.Length);
        }
        finally
        {
            foreach (var mid in mids.Where(mid => mid != 0))
                Marshal.FreeCoTaskMem(mid);

            for (var index = 0; index < sends.Count; index++)
            {
                if (videos[index] != 0)
                    videoSources[index]!.Release();

                if (audios[index] != 0)
                    audioSources[index]!.Release();
            }
        }
    }

    public IVideoSendSource? CreateVideoSource(int width, int height, int maxFramerate, IVideoSendListener listener) =>
        NativeVideoSource.Create(width, height, maxFramerate, listener);

    public IAudioSendSource? CreateAudioSource() => NativeAudioSource.Create();

    public void SetMicrophoneEnabled(bool isEnabled) => Run(peer => NativeMethods.PeerSetMicrophoneEnabled(peer, isEnabled ? 1 : 0));

    public bool SetMicrophone(AudioInput input, NoiseSuppressionLevel noiseSuppression, bool isEchoCancellationEnabled,
        bool isAutoGainControlEnabled)
    {
        lock (_mediaLock)
        {
            if (_isClosed)
                return false;
            var settings = (input, noiseSuppression, isEchoCancellationEnabled, isAutoGainControlEnabled);
            if (_settings == settings && _microphone != null)
                return true;
            // The sound of a host goes out as it was written, past the processing of GStreamer
            var microphone = input is PcmAudioInput pcm
                ? new PcmMicrophone(pcm, _volume)
                : _runtime.Audio.CreateMicrophone(input, _volume, noiseSuppression, _voiceGate,
                    isEchoCancellationEnabled, isAutoGainControlEnabled);
            if (microphone == null)
                return false;
            var previous = _microphone;
            if (previous != null)
                previous.SamplesReady -= Capture;
            microphone.SamplesReady += Capture;
            if (!microphone.Start())
            {
                microphone.SamplesReady -= Capture;
                microphone.Dispose();
                if (previous != null)
                    previous.SamplesReady += Capture;
                return false;
            }
            Volatile.Write(ref _microphone, microphone);
            _settings = settings;
            previous?.Dispose();
            return true;
        }
    }

    public void SetMicrophoneVolume(double volume)
    {
        lock (_mediaLock)
        {
            _volume = volume;
            _microphone?.SetVolume(volume);
        }
    }

    public void StopMicrophone()
    {
        SetMicrophoneEnabled(false);
        lock (_mediaLock)
        {
            ReleaseMicrophone();
            _settings = null;
            _voiceGate = null;
        }
    }

    // Under _mediaLock. The reader is stopped outside the native-call lock so its last frame
    // can finish while capture ownership returns to another active peer.
    private void ReleaseMicrophone()
    {
        var microphone = Interlocked.Exchange(ref _microphone, null);
        if (microphone == null)
            return;
        microphone.SamplesReady -= Capture;
        microphone.Dispose();
    }

    private void Capture(ReadOnlySpan<short> frame)
    {
        var length = frame.Length;
        fixed (short* samples = frame)
        {
            var data = (nint)samples;
            Run(peer => NativeMethods.PeerCapture(peer, (short*)data, length, 48000, 1));
        }
    }

    public void SetVoiceGate(VoiceGateOptions? voiceGate)
    {
        lock (_mediaLock)
        {
            _voiceGate = voiceGate;
            _microphone?.SetVoiceGate(voiceGate);
        }
    }

    public void SetVolume(string mid, double volume) => Run(peer => NativeMethods.PeerSetVolume(peer, mid, volume));

    // Cleared once a library built before 1.1.0 turns out to lack the function
    private static volatile bool _canSetJitterBuffer = true;

    /// <summary>False once the library turned out to be too old to set the receive buffers.</summary>
    internal static bool CanSetJitterBuffer => _canSetJitterBuffer;

    public void SetJitterBuffer(string mid, int minDelayMs)
    {
        if (!_canSetJitterBuffer)
            return;

        Run(peer =>
        {
            try
            {
                NativeMethods.PeerSetJitterBuffer(peer, mid, minDelayMs);
            }
            catch (EntryPointNotFoundException)
            {
                _canSetJitterBuffer = false;
            }
        });
    }

    // Cleared once a library built before 0.8.2 turns out to lack the function
    private static volatile bool _canReceiveVoices = true;

    public bool SetVoiceReceiving(bool isReceiving)
    {
        if (!_canReceiveVoices)
            return false;

        var isSet = true;
        Run(peer =>
        {
            try
            {
                NativeMethods.PeerSetVoiceReceiver(peer, isReceiving ? &OnVoiceAudio : null);
            }
            catch (EntryPointNotFoundException)
            {
                _canReceiveVoices = false;
                isSet = false;
            }
        });
        return isSet;
    }

    // The mids are the numbers of the sections: the small ones are kept, so that 100 calls a second of every
    // voice do not each make a string
    private static readonly string[] Mids = Enumerable.Range(0, 256)
        .Select(index => index.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();

    private static string MidOf(byte* mid)
    {
        var index = 0;
        var length = 0;

        // Read up to the end of the string only, never past it
        for (; length < 4 && mid[length] is >= (byte)'0' and <= (byte)'9'; length++)
            index = index * 10 + (mid[length] - '0');

        return length > 0 && mid[length] == 0 && index < Mids.Length
            ? Mids[index]
            : Marshal.PtrToStringUTF8((nint)mid) ?? string.Empty;
    }

    // flowrate_webrtc reads it all every time
    public void RequestStats(bool isDetailed) => Run(NativeMethods.PeerRequestStats);

    /// <summary>
    /// Silences the callbacks at once and destroys the peer in the background: it may be called on
    /// a thread of libwebrtc, and destroying waits for them.
    /// </summary>
    public void Dispose()
    {
        lock (_lock)
        {
            if (_isClosed)
                return;
            _isClosed = true;
        }
        _runtime.Audio.Failed -= OnAudioFailed;
        lock (_mediaLock)
            ReleaseMicrophone();

        Task.Run(() =>
        {
            SpinWait.SpinUntil(() => Volatile.Read(ref _calls) == 0);

            // No callback comes once it returns, so the handle is free to go
            _runtime.DestroyPeer(_peer);
            _self.Free();
        });
    }

    private void Run(Action<nint> call)
    {
        lock (_lock)
        {
            if (_isClosed)
                return;

            Interlocked.Increment(ref _calls);
        }

        try
        {
            call(_peer);
        }
        finally
        {
            Interlocked.Decrement(ref _calls);
        }
    }

    private static IMediaPeerListener? ListenerOf(nint context) =>
        GCHandle.FromIntPtr(context).Target is NativeMediaPeer { _isClosed: false } peer ? peer._listener : null;

    // The callbacks come on the threads of libwebrtc, where an exception may not go; the listener
    // catches its own

    [UnmanagedCallersOnly]
    private static void OnState(nint context, int state) =>
        ListenerOf(context)?.OnConnectionChanged((WebRTCConnectionState)state);

    [UnmanagedCallersOnly]
    private static void OnNegotiated(nint context, byte* localSdp) =>
        ListenerOf(context)?.OnNegotiated(Marshal.PtrToStringUTF8((nint)localSdp) ?? string.Empty);

    [UnmanagedCallersOnly]
    private static void OnOffered(nint context, byte* localSdp) =>
        ListenerOf(context)?.OnOffered(Marshal.PtrToStringUTF8((nint)localSdp) ?? string.Empty);

    [UnmanagedCallersOnly]
    private static void OnFailed(nint context, byte* error) =>
        ListenerOf(context)?.OnFailed(Marshal.PtrToStringUTF8((nint)error) ?? "unknown");

    [UnmanagedCallersOnly]
    private static void OnVoiceAudio(nint context, byte* mid, short* samples, int frames, int sampleRate, int channels)
    {
        try
        {
            ListenerOf(context)?.OnVoiceAudio(MidOf(mid), new ReadOnlySpan<short>(samples, frames * channels),
                sampleRate, channels);
        }
        catch
        {
            // The audio thread of libwebrtc may not see an exception; the listener catches its own
        }
    }

    [UnmanagedCallersOnly]
    private static void OnStats(nint context, byte* json)
    {
        try
        {
            var text = Marshal.PtrToStringUTF8((nint)json) ?? "[]";

            if (GCHandle.FromIntPtr(context).Target is NativeMediaPeer { _isClosed: false } peer)
            {
                var microphone = Volatile.Read(ref peer._microphone);
                var stats = StatsReader.Read(text);
                var levels = stats.Levels.Where(level => level.Mid != null)
                    .Append(new VoiceLevel(null, microphone?.TakeLevel() ?? 0)).ToArray();
                Client.Core.Media.VoiceGateSummary? summary = null;
                var now = Environment.TickCount64;
                if (now - peer._gateSummaryTaken >= 60_000)
                {
                    peer._gateSummaryTaken = now;
                    summary = microphone?.TakeGateSummary();
                }
                peer._listener.OnStats(stats with { Levels = levels, GateSummary = summary });
            }
        }
        catch
        {
            // A report that does not read is skipped; the next one comes in 200 ms
        }
    }
}
