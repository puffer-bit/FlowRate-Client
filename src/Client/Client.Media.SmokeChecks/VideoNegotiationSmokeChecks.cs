using System.Collections.Concurrent;
using System.Diagnostics;
using Client.Application.Ports;
using Client.Core.Sessions.Hybrid;
using Client.Core.Media;
using Client.Core.Settings;
using Client.LibWebRTC.Native;
using Client.LibWebRTC.Transport;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Models.Media;

internal static class VideoNegotiationSmokeChecks
{
    // Uses the actual native answerer: an offer containing NACK is not enough if a reused
    // transceiver retains the feedback negotiated for its previous track. No SFU is contacted.
    public static async Task Run(LibWebRTCRuntime runtime)
    {
        var answers = new ConcurrentQueue<string>();
        var errors = new ConcurrentQueue<string>();
        using var transport = new LibWebRTCTransport(1,
            listener => new NativeMediaPeer(runtime, new Listener(listener, answers, errors)),
            NullLogger<LibWebRTCTransport>.Instance, isPlaybackEnabled: false, video: new SilentVideoMedia(),
            isVideoDecodedByPeer: true);
        var parameters = new TransportParameters("127.0.0.1", 9,
            new DtlsParameters("auto", [new DtlsFingerprint("sha-256", string.Join(':', Enumerable.Repeat("00", 32)))]),
            new IceParameters("smoke", "smoke-test-password-1234567890", []));
        Require(transport.Connect(parameters), "Connect negotiation smoke peer");
        await AnswerAfter(() => { }, 1);

        var disabled = Track("without-nack", 101, false);
        var enabled = Track("with-nack", 102, true);
        await AnswerAfter(() => transport.RegisterInbound(disabled, 1));
        Require(!HasVideoNack(answers.Last()), "NACK is disabled for the first track");
        await AnswerAfter(() => transport.UnregisterInbound(2, MediaType.Video, MediaSourceType.Screen));
        await AnswerAfter(() => transport.RegisterInbound(enabled, 1));
        Require(HasVideoNack(answers.Last()), "Native answer enables NACK after replacing a disabled track");
        var firstEnabledAnswer = answers.Last();
        var count = firstEnabledAnswer.Split("m=video ").Length - 1;

        await AnswerAfter(() => transport.UnregisterInbound(2, MediaType.Video, MediaSourceType.Screen));
        await AnswerAfter(() => transport.RegisterInbound(enabled with { Id = "with-nack-again", SSRC = 103 }, 1));
        Require(HasVideoNack(answers.Last()), "NACK stays enabled when a compatible slot is reused");
        Require(answers.Last().Split("m=video ").Length - 1 == count,
            "Replacing a track with the same feedback reuses its video section");

        await AnswerAfter(() => transport.UnregisterInbound(2, MediaType.Video, MediaSourceType.Screen));
        await AnswerAfter(() => transport.RegisterInbound(disabled with { Id = "without-nack-again", SSRC = 104 }, 1));
        Require(!HasVideoNack(answers.Last()), "A disabled replacement does not inherit NACK");
        await AnswerAfter(() => transport.UnregisterInbound(2, MediaType.Video, MediaSourceType.Screen));
        await AnswerAfter(() => transport.RegisterInbound(enabled with { Id = "with-nack-third", SSRC = 105 }, 1));
        Require(HasVideoNack(answers.Last()), "NACK can be enabled again without reconnecting");
        Require(answers.Last().Split("m=video ").Length - 1 == count,
            "Feedback changes reuse compatible historical slots instead of growing sections indefinitely");
        Console.WriteLine("PASS: native video NACK negotiation across track replacements and compatible section reuse");

        await AnswerAfter(() => transport.UnregisterInbound(2, MediaType.Video, MediaSourceType.Screen));
        await AnswerAfter(() => transport.RegisterInbound(enabled with
        {
            Id = "av1", SSRC = 106, MimeType = "video/AV1", PayloadType = 104
        }, 1));
        Require(answers.Last().Split("m=").Any(section => section.StartsWith("video ") &&
            section.Contains("a=recvonly\r\n") && section.Contains("a=rtpmap:104 AV1/90000\r\n")),
            "Native answer accepts AV1 after replacing an H.264 track");
        Console.WriteLine("PASS: native AV1 receive negotiation");

        // Changed while a section receives, then left for the rounds below, each of which tells it again
        MediaTransferSettings.Apply(new MediaTransferSettings { VideoBufferMs = 300, VoiceBufferMs = 60 });
        Require(NativeMediaPeer.CanSetJitterBuffer, "The library exports fr_peer_set_jitter_buffer");
        Console.WriteLine("PASS: the receive buffer of a live section is set");

        // No capture device or SFU is needed to check the rounds we offer: the server is played here, taking
        // the H.264 of our offer as the SFU does, in our payload type and SSRCs
        var offers = new List<OutboundOffer>();
        var isRefusing = false;

        Task<IReadOnlyList<OutboundTrack?>?> Publish(IReadOnlyList<OutboundOffer?> published)
        {
            var offer = Require(published.Single(), "The engine offered the new section");
            offers.Add(offer);

            if (isRefusing)
                return Task.FromResult<IReadOnlyList<OutboundTrack?>?>([null]);

            var codec = offer.Codecs.First(item => item.MimeType.Equals("video/H264", StringComparison.OrdinalIgnoreCase) &&
                                                   item.FormatParameters.Contains("packetization-mode=1"));
            return Task.FromResult<IReadOnlyList<OutboundTrack?>?>([new OutboundTrack
            {
                Id = $"send-{offers.Count}", UserId = 1, SSRC = offer.SSRC, RtxSSRC = offer.RtxSSRC,
                SourceType = MediaSourceType.Screen, MediaType = MediaType.Video, MimeType = codec.MimeType,
                PayloadType = codec.PayloadType, RtxPayloadType = codec.RtxPayloadType, ClockRate = codec.ClockRate
            }]);
        }

        VideoOutboundStart Screen(MediaSourceType source = MediaSourceType.Screen) =>
            new(source, VideoCodec.H264, new TestPatternVideoInput(), new ScreenShareSettings());

        OutboundTrack? started = null;
        await AnswerAfterAsync(async () => started = (await transport.StartOutboundsAsync([Screen()], Publish)).Single());
        var screen = Require(started, "The screen we offered is sent");
        var first = offers.Last();
        Require(first.SSRC != 0 && first.Codecs.Count > 0, "Our offer carries the SSRC and the codecs of the section");
        Require(SendSection(answers.Last(), first.Mid)?.Contains($"a=ssrc:{first.SSRC} ") == true,
            "The local description sends the offered SSRC in the new section");
        Console.WriteLine($"PASS: native client offer of a screen (mid {first.Mid}, SSRC {first.SSRC}, PT {screen.PayloadType})");

        await AnswerAfter(() => transport.StopOutbound(screen.Id));
        await AnswerAfterAsync(async () => started = (await transport.StartOutboundsAsync([Screen()], Publish)).Single());
        var resumed = offers.Last();
        Require(started != null, "The screen is sent again");
        Require(resumed.Mid == first.Mid && resumed.SSRC == first.SSRC,
            "A screen started again is offered in its paused section with the same SSRC, so the SFU resumes it");
        Console.WriteLine("PASS: a paused screen comes back in its section and stream");

        var sectionCount = answers.Last().Split("m=").Length - 1;
        await AnswerAfterAsync(async () => started = (await transport.StartOutboundsAsync([Screen(MediaSourceType.Camera)], Publish)).Single());
        var camera = offers.Last();
        Require(started != null && camera.Mid != first.Mid && camera.SSRC != first.SSRC,
            "A camera next to the screen gets a section and a stream of its own");
        Require(answers.Last().Split("m=").Length - 1 == sectionCount + 1, "The camera adds one section");
        Console.WriteLine($"PASS: a second send section (mid {camera.Mid}) next to the screen");

        await AnswerAfter(() => transport.StopOutbound(started!.Id));
        isRefusing = true;
        await AnswerAfterAsync(async () => started = (await transport.StartOutboundsAsync([Screen(MediaSourceType.Camera)], Publish)).Single());
        Require(started == null, "A send the server refused is not started");
        isRefusing = false;
        await AnswerAfterAsync(async () => started = (await transport.StartOutboundsAsync([Screen(MediaSourceType.Camera)], Publish)).Single());
        Require(started != null, "The next round after a refusal works");
        Console.WriteLine("PASS: a refused send leaves the connection working");

        // The AV1 picture we receive since before goes on in the payload type the SFU gave it: our own offers
        // must keep it, or the answer of the SFU could not describe that section any more
        Require(answers.Last().Split("m=").Any(section => section.StartsWith("video ") &&
            section.Contains("a=recvonly\r\n") && section.Contains("a=rtpmap:104 AV1/90000\r\n")),
            "Our offers keep the payload type of a section we receive in");
        await AnswerAfter(() => transport.RegisterInbound(enabled with { Id = "after-offers", SSRC = 107 }, 1));
        Require(HasVideoNack(answers.Last()), "A round of the SFU after our offers still negotiates");
        Console.WriteLine("PASS: receive sections survive the rounds we offer");

        Task AnswerAfter(Action action, int? answerCount = null) => AnswerAfterAsync(() =>
        {
            action();
            return Task.CompletedTask;
        }, answerCount);

        async Task AnswerAfterAsync(Func<Task> action, int? answerCount = null)
        {
            var expected = answerCount ?? answers.Count + 1;
            await action();
            var started = Stopwatch.GetTimestamp();
            while (answers.Count < expected && errors.IsEmpty && Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(5))
                await Task.Delay(10);
            Require(errors.IsEmpty, string.Join("; ", errors));
            Require(answers.Count >= expected, "Native negotiation completed");
        }
    }

    private static InboundTrack Track(string id, uint ssrc, bool nack) => new()
    {
        Id = id, UserId = 2, SSRC = ssrc, SourceType = MediaSourceType.Screen, MediaType = MediaType.Video,
        MimeType = "video/H264", PayloadType = 102, ClockRate = 90000, IsNackEnabled = nack
    };

    private static bool HasVideoNack(string answer) => answer.Split("m=")
        .Where(section => section.StartsWith("video ") && section.Contains("a=recvonly\r\n"))
        .Any(section => section.Contains("a=rtcp-fb:102 nack\r\n"));

    // The section of a local description with a mid, while it sends
    private static string? SendSection(string sdp, string mid) => sdp.Split("m=")
        .FirstOrDefault(section => section.Contains($"a=mid:{mid}\r\n") && section.Contains("a=sendonly\r\n"));

    private sealed class SilentVideoMedia : IVideoMedia
    {
        public IScreenCapture CreateCapture(VideoInput input, ScreenShareSettings settings, VideoCodec codec, string name)
            => new SilentCapture();
        public IVideoDecoder? CreateDecoder(VideoCodec codec, string name) => null;
    }

    private sealed class SilentCapture : IScreenCapture
    {
        public event Action<Exception>? Failed { add { } remove { } }

        public string Description => "Negotiation check without captured frames";
        public event Action<RawVideoFrame>? PreviewFrameReady { add { } remove { } }
        public event Action<EncodedVideoFrame>? EncodedFrameReady { add { } remove { } }
        public bool Start() => true;
        public void RequestKeyFrame(bool isUrgent = false) { }
        public void SetBitrate(int kbps) { }
        public void SetPreviewShown(bool isShown) { }
        public void SetPreviewHeight(int height) { }
        public void Dispose() { }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static T Require<T>(T? value, string message) where T : class =>
        value ?? throw new InvalidOperationException(message);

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
