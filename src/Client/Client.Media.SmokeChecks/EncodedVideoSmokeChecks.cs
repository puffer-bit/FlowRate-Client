using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Client.Application.Ports;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Client.GStreamer.Video;
using Client.LibWebRTC.Native;
using Client.LibWebRTC.Transport;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Models.Media;

/// <summary>
/// A host without a media engine over the real native peer: the voices are pulled by the clock of
/// <see cref="SilentVoiceAudioDevice"/>, a screen goes out from an <see cref="EncodedVideoInput"/> fed by an encoder of
/// the host (GStreamer here, as ffmpeg would be), and a received screen is registered with nothing to decode it. No
/// SFU is contacted: the server is played here, as in <see cref="VideoNegotiationSmokeChecks"/>.
/// </summary>
internal static class EncodedVideoSmokeChecks
{
    public static async Task Run()
    {
        var pulls = 0;
        using var device = new CountingDevice(() => Interlocked.Increment(ref pulls));
        var runtime = new LibWebRTCRuntime(device, NullLogger<LibWebRTCRuntime>.Instance);
        Require(runtime.TryLoad(), runtime.Load() ?? "Load native runtime");

        var answers = new ConcurrentQueue<string>();
        var errors = new ConcurrentQueue<string>();
        using var transport = new LibWebRTCTransport(1,
            listener => new NativeMediaPeer(runtime, new Listener(listener, answers, errors)),
            NullLogger<LibWebRTCTransport>.Instance, isPlaybackEnabled: false,
            videoReceiver: new NativeVideoReceiver());
        var parameters = new TransportParameters("127.0.0.1", 9,
            new DtlsParameters("auto", [new DtlsFingerprint("sha-256", string.Join(':', Enumerable.Repeat("00", 32)))]),
            new IceParameters("smoke", "smoke-test-password-1234567890", []));
        Require(transport.Connect(parameters), "Connect the peer without a media engine");
        await Until(() => answers.Count >= 1 || !errors.IsEmpty, "The first round is negotiated");
        Require(errors.IsEmpty, string.Join("; ", errors));

        await Until(() => Volatile.Read(ref pulls) >= 20, "The silent device pulls the voices without GStreamer");
        Console.WriteLine($"PASS: the voices are pulled by the managed clock ({Volatile.Read(ref pulls)} pulls)");

        // Received with nothing to decode it: the section is there, the pictures would be handed out encoded
        var count = answers.Count;
        transport.RegisterInbound(new InboundTrack
        {
            Id = "watched", UserId = 2, SSRC = 201, SourceType = MediaSourceType.Screen, MediaType = MediaType.Video,
            MimeType = "video/H264", PayloadType = 102, ClockRate = 90000, IsNackEnabled = true
        }, 1);
        await Until(() => answers.Count > count || !errors.IsEmpty, "The watched screen is negotiated");
        Require(errors.IsEmpty, string.Join("; ", errors));
        Require(answers.Last().Split("m=").Any(section => section.StartsWith("video ") && section.Contains("a=recvonly\r\n")),
            "A screen is received without a media engine");
        Console.WriteLine("PASS: a screen is received without a media engine");

        // Sent from pictures the host encodes: the session asks for H.264
        var input = new EncodedVideoInput();
        EncodedVideoFormat? format = null;
        var stopped = 0;
        var keyFramesAsked = 0;
        input.Started += started => format = started;
        input.Stopped += () => Interlocked.Increment(ref stopped);

        var settings = new ScreenShareSettings { MaxHeight = 480, Framerate = 30 };
        using var encoder = Require(new GstVideoMedia(NullLoggerFactory.Instance)
            .CreateCapture(new TestPatternVideoInput(), settings, VideoCodec.H264, "host encoder"), "The encoder of the host");
        input.KeyFrameRequested += () =>
        {
            Interlocked.Increment(ref keyFramesAsked);
            encoder.RequestKeyFrame();
        };

        var accepted = 0;
        var acceptedKeyFrames = 0;
        encoder.EncodedFrameReady += frame =>
        {
            var data = new byte[frame.Length];
            Marshal.Copy(frame.Data, data, 0, frame.Length);

            if (!input.WriteFrame(data, frame.IsKeyFrame))
                return;

            Interlocked.Increment(ref accepted);

            if (frame.IsKeyFrame)
                Interlocked.Increment(ref acceptedKeyFrames);
        };

        Task<IReadOnlyList<OutboundTrack?>?> Publish(IReadOnlyList<OutboundOffer?> published)
        {
            var offer = Require(published.Single(), "The engine offered the new section");
            var codec = offer.Codecs.First(item => item.MimeType.Equals("video/H264", StringComparison.OrdinalIgnoreCase) &&
                                                   item.FormatParameters.Contains("packetization-mode=1"));
            return Task.FromResult<IReadOnlyList<OutboundTrack?>?>([new OutboundTrack
            {
                Id = "encoded", UserId = 1, SSRC = offer.SSRC, RtxSSRC = offer.RtxSSRC,
                SourceType = MediaSourceType.Screen, MediaType = MediaType.Video, MimeType = codec.MimeType,
                PayloadType = codec.PayloadType, RtxPayloadType = codec.RtxPayloadType, ClockRate = codec.ClockRate
            }]);
        }

        var track = (await transport.StartOutboundsAsync(
            [new VideoOutboundStart(MediaSourceType.Screen, VideoCodec.H264, input, settings)], Publish)).Single();
        Require(track != null, "A screen from an EncodedVideoInput is sent without a media engine");
        Require(format?.Codec == VideoCodec.H264 && format.MaxHeight == 480 && format.Framerate == 30,
            $"The host is told the format to encode in: {format}");

        Require(encoder.Start(), "Start the encoder of the host");
        await Until(() => Volatile.Read(ref accepted) >= 30 && Volatile.Read(ref acceptedKeyFrames) >= 1,
            "The pictures of the host go into libwebrtc");
        Console.WriteLine($"PASS: {Volatile.Read(ref accepted)} pictures encoded by the host were sent, " +
                          $"{Volatile.Read(ref acceptedKeyFrames)} keyframes, {Volatile.Read(ref keyFramesAsked)} asked for");

        transport.StopOutbound(track!.Id);
        Require(Volatile.Read(ref stopped) == 1, "The host is told the screen stopped");
        Require(!input.WriteFrame([0, 0, 0, 1, 0x65], isKeyFrame: true), "Nothing is sent once it stopped");
        Console.WriteLine("PASS: a stopped screen tells the host and takes nothing more");
    }

    private static T Require<T>(T? value, string message) where T : class =>
        value ?? throw new InvalidOperationException(message);

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static async Task Until(Func<bool> condition, string message)
    {
        var started = Stopwatch.GetTimestamp();

        while (!condition())
        {
            if (Stopwatch.GetElapsedTime(started) > TimeSpan.FromSeconds(10))
                throw new InvalidOperationException(message);

            await Task.Delay(10);
        }
    }

    private sealed class CountingDevice(Action onPull) : IVoiceAudioDevice, IDisposable
    {
        private readonly SilentVoiceAudioDevice _inner = new();

        public event Action<string>? Failed
        {
            add { }
            remove { }
        }

        public bool StartPlayback(AudioPlayoutHandler read) => _inner.StartPlayback(samples =>
        {
            read(samples);
            onPull();
        });

        public void StopPlayback() => _inner.StopPlayback();

        public IProcessedMicrophone? CreateMicrophone(AudioInput input, double volume,
            Client.Core.Settings.NoiseSuppressionLevel suppression, Client.Core.Settings.VoiceGateOptions? gate,
            bool echoCancellation, bool autoGainControl) =>
            _inner.CreateMicrophone(input, volume, suppression, gate, echoCancellation, autoGainControl);

        public void Dispose() => _inner.Dispose();
    }

    private sealed class Listener(IMediaPeerListener inner, ConcurrentQueue<string> answers,
        ConcurrentQueue<string> errors) : IMediaPeerListener
    {
        public void OnNegotiated(string sdp)
        {
            inner.OnNegotiated(sdp);
            answers.Enqueue(sdp);
        }

        public void OnFailed(string error)
        {
            errors.Enqueue(error);
            inner.OnFailed(error);
        }

        public void OnOffered(string localSdp) => inner.OnOffered(localSdp);
        public void OnStats(TransportStats stats) => inner.OnStats(stats);
        public void OnConnectionChanged(WebRTCConnectionState state) => inner.OnConnectionChanged(state);
    }
}
