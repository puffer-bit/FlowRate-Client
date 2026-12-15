using System.Runtime.InteropServices;

namespace Client.LibWebRTC.Native;

/// <summary>
/// The functions of flowrate_webrtc.h, the C interface over libwebrtc next to the executable.
/// </summary>
internal static unsafe partial class NativeMethods
{
    private const string Library = "flowrate_webrtc";

    [StructLayout(LayoutKind.Sequential)]
    public struct PeerCallbacks
    {
        public delegate* unmanaged<nint, int, void> State;
        public delegate* unmanaged<nint, byte*, void> Negotiated;
        public delegate* unmanaged<nint, byte*, void> Failed;
        public delegate* unmanaged<nint, byte*, void> Stats;
        public delegate* unmanaged<nint, byte*, void> Offered;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VideoSourceCallbacks
    {
        public delegate* unmanaged<nint, int, void> Bitrate;
        public delegate* unmanaged<nint, void> KeyFrame;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SendSection
    {
        // Null for a new section of the offer
        public byte* Mid;
        // 0 audio, 1 video
        public int Kind;
        public nint Video;
        public nint Audio;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VideoSendStats
    {
        public long Pushed;
        public long Encoded;
        public long QueueSumUs;
        public long QueueMaxUs;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VideoReceiveStats
    {
        public long Frames;
        public long WaitSumUs;
        public long WaitMaxUs;
        public long HandoffSumUs;
        public long HandoffMaxUs;
    }

    [LibraryImport(Library, EntryPoint = "fr_set_log")]
    public static partial void SetLog(delegate* unmanaged<int, byte*, void> callback, int minSeverity);

    [LibraryImport(Library, EntryPoint = "fr_audio_bridge_version")]
    public static partial int AudioBridgeVersion();

    [LibraryImport(Library, EntryPoint = "fr_pull_playout")]
    public static partial void PullPlayout(short* samples);

    [LibraryImport(Library, EntryPoint = "fr_initialize")]
    public static partial int Initialize();

    [LibraryImport(Library, EntryPoint = "fr_peer_create")]
    public static partial nint PeerCreate(PeerCallbacks* callbacks, nint context);

    [LibraryImport(Library, EntryPoint = "fr_peer_negotiate", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void PeerNegotiate(nint peer, string offer, SendSection* sends, int sendCount);

    [LibraryImport(Library, EntryPoint = "fr_peer_offer")]
    public static partial void PeerOffer(nint peer, SendSection* sends, int sendCount);

    [LibraryImport(Library, EntryPoint = "fr_peer_answer", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void PeerAnswer(nint peer, string answer);

    [LibraryImport(Library, EntryPoint = "fr_peer_set_microphone_enabled")]
    public static partial void PeerSetMicrophoneEnabled(nint peer, int isEnabled);

    [LibraryImport(Library, EntryPoint = "fr_peer_capture")]
    public static partial void PeerCapture(nint peer, short* samples, int frames, int sampleRate, int channels);

    [LibraryImport(Library, EntryPoint = "fr_peer_set_volume", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void PeerSetVolume(nint peer, string mid, double volume);

    // Missing from a library built before 1.1.0: the caller catches EntryPointNotFoundException
    [LibraryImport(Library, EntryPoint = "fr_peer_set_jitter_buffer", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void PeerSetJitterBuffer(nint peer, string mid, int minDelayMs);

    // Missing from a library built before 0.8.2: the caller catches EntryPointNotFoundException
    [LibraryImport(Library, EntryPoint = "fr_peer_set_voice_receiver")]
    public static partial void PeerSetVoiceReceiver(nint peer,
        delegate* unmanaged<nint, byte*, short*, int, int, int, void> onAudio);

    [LibraryImport(Library, EntryPoint = "fr_peer_request_stats")]
    public static partial void PeerRequestStats(nint peer);

    [LibraryImport(Library, EntryPoint = "fr_peer_destroy")]
    public static partial void PeerDestroy(nint peer);

    [LibraryImport(Library, EntryPoint = "fr_set_video_receiver")]
    public static partial void SetVideoReceiver(delegate* unmanaged<nint, uint, byte*, int, long, int, void> onFrame,
        nint context);

    [LibraryImport(Library, EntryPoint = "fr_video_request_keyframe")]
    public static partial void VideoRequestKeyFrame(uint ssrc);

    [LibraryImport(Library, EntryPoint = "fr_video_source_create")]
    public static partial nint VideoSourceCreate(VideoSourceCallbacks* callbacks, nint context, int width, int height,
        int maxFramerate);

    [LibraryImport(Library, EntryPoint = "fr_video_source_push")]
    public static partial void VideoSourcePush(nint source, byte* data, int size, int isKeyFrame);

    [LibraryImport(Library, EntryPoint = "fr_video_source_take_stats")]
    public static partial void VideoSourceTakeStats(nint source, VideoSendStats* stats);

    [LibraryImport(Library, EntryPoint = "fr_video_take_receive_stats")]
    public static partial int VideoTakeReceiveStats(uint ssrc, VideoReceiveStats* stats);

    [LibraryImport(Library, EntryPoint = "fr_video_source_destroy")]
    public static partial void VideoSourceDestroy(nint source);

    [LibraryImport(Library, EntryPoint = "fr_audio_source_create")]
    public static partial nint AudioSourceCreate();

    [LibraryImport(Library, EntryPoint = "fr_audio_source_push")]
    public static partial void AudioSourcePush(nint source, short* samples, int frames, int sampleRate, int channels);

    [LibraryImport(Library, EntryPoint = "fr_audio_source_destroy")]
    public static partial void AudioSourceDestroy(nint source);
}
