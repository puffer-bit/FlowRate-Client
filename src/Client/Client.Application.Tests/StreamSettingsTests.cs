using System.Reflection;
using Client.Application.Coordinator;
using Client.Application.Ports;
using Client.Application.Sessions.Hybrid;
using Client.Core.Coordinator;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Client.Core.Settings;
using Client.Core.Users;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Enums;
using Shared.Enums.WebRTC;
using Shared.Models.Media;
using Shared.Protocol;
using Xunit;
using Stub = Client.Application.Tests.HybridSessionNodeWaitingTests.Stub;

namespace Client.Application.Tests;

public sealed class StreamSettingsTests
{
    private readonly List<VideoOutboundStart> _starts = [];
    private readonly List<OutboundOffer> _offers = [];
    private int _replaced;
    private readonly List<bool> _stops = [];

    private HybridSession Create(MediaSettings media, IMediaCapabilities? capabilities = null, params string[] features)
    {
        var coordinator = DispatchProxy.Create<ICoordinatorSession, Stub>();
        ((Stub)(object)coordinator).Call = (name, args) => name switch
        {
            "get_CoordinatorModel" => new CoordinatorSessionModel { Features = features },
            nameof(ICoordinatorSession.GetCurrentUser) =>
                new UserModel { Id = 1, CoordinatorInstanceId = "c", Username = "me" },
            nameof(ICoordinatorSession.StartScreenShareInHybridSession) => StartScreen((OutboundOffer)args![1]!),
            nameof(ICoordinatorSession.SetScreenDrawingInHybridSession) => SetDrawing((bool)args![1]!, (IReadOnlyCollection<int>)args[2]!),
            nameof(ICoordinatorSession.StopScreenShareInHybridSession) => Stop((bool)args![1]!),
            _ => throw new NotSupportedException(name)
        };
        var transport = DispatchProxy.Create<IWebRTCTransport, Stub>();
        ((Stub)(object)transport).Call = (name, args) => name switch
        {
            nameof(IWebRTCTransport.StartOutboundsAsync) =>
                Start((IReadOnlyList<OutboundStart>)args![0]!, (PublishOutbounds)args[1]!),
            nameof(IWebRTCTransport.ReplaceOutbound) => ++_replaced > 0,
            _ => null
        };
        var factory = DispatchProxy.Create<IWebRTCTransportFactory, Stub>();
        ((Stub)(object)factory).Call = (_, _) => transport;
        return new HybridSession(new HybridSessionModel
        {
            Id = 7, Name = "room", Capacity = 10, SessionType = SessionType.Hybrid,
            EngineType = WebRTCEngine.Mediasoup, Media = media
        }, coordinator, factory, NullLogger<HybridSession>.Instance, capabilities: capabilities);
    }

    private Task<RequestResult> Stop(bool isRestarting)
    {
        _stops.Add(isRestarting);
        return Task.FromResult(RequestResult.Success);
    }

    private async Task<IReadOnlyList<OutboundTrack?>> Start(IReadOnlyList<OutboundStart> starts, PublishOutbounds publish)
    {
        _starts.Add((VideoOutboundStart)starts[0]);
        var published = await publish([new OutboundOffer { Mid = "0", SSRC = 1, Codecs = [] }]);
        return [published?[0]];
    }

    private Task<RequestResult<ScreenShareOutbounds?>> StartScreen(OutboundOffer offer)
    {
        _offers.Add(offer);
        return Task.FromResult(new RequestResult<ScreenShareOutbounds?>(new ScreenShareOutbounds(new OutboundTrack
        {
            Id = $"screen-{_offers.Count}", UserId = 1, SSRC = 1, SourceType = MediaSourceType.Screen,
            MediaType = MediaType.Video, MimeType = $"video/{offer.Settings?.VideoCodec ?? WebRTCVideoCodecs.AV1}",
            PayloadType = 96, ClockRate = 90000
        }, null)));
    }

    private readonly List<(bool IsAllowed, int[] Forbidden)> _drawing = [];

    private Task<RequestResult> SetDrawing(bool isAllowed, IReadOnlyCollection<int> forbidden)
    {
        _drawing.Add((isAllowed, forbidden.ToArray()));
        return Task.FromResult(RequestResult.Success);
    }

    [Fact]
    public async Task EveryStartOfAShareTellsWhoMayDraw()
    {
        using var session = Create(new MediaSettings(), features: ServerFeatures.ScreenDrawing);

        // Nothing to tell before there is a share
        await session.SetScreenDrawingAsync(true, [5]);
        Assert.Empty(_drawing);

        await session.StartScreenShareAsync(new MonitorVideoInput(1), new ScreenShareSettings());
        await session.SetScreenDrawingAsync(false, []);
        await session.StopScreenShareAsync();
        await session.StartScreenShareAsync(new MonitorVideoInput(1), new ScreenShareSettings());

        Assert.Equal([true, false, false], _drawing.Select(told => told.IsAllowed));
        Assert.Equal([5], _drawing[0].Forbidden);
    }

    [Fact]
    public async Task AServerWithoutDrawingIsNotAsked()
    {
        using var session = Create(new MediaSettings());

        await session.StartScreenShareAsync(new MonitorVideoInput(1), new ScreenShareSettings());
        Assert.True((await session.SetScreenDrawingAsync(true, [])).IsSuccess);

        Assert.Empty(_drawing);
    }

    [Fact]
    public async Task AutomaticIsNeverAv1_EvenInASessionThatHasIt()
    {
        using var session = Create(new MediaSettings(WebRTCVideoCodecs.AV1, WebRTCVideoCodecs.AV1),
            features: ServerFeatures.StreamSettings);

        Assert.True((await session.StartScreenShareAsync(new MonitorVideoInput(1), new ScreenShareSettings())).IsSuccess);

        Assert.Equal(VideoCodec.H264, Assert.Single(_starts).Codec);
        Assert.Equal(new OutboundStreamSettings { VideoCodec = WebRTCVideoCodecs.H264 }, Assert.Single(_offers).Settings);
        Assert.Equal(VideoCodec.H264, session.GetSendCodec(MediaSourceType.Camera, new ScreenShareSettings()));
    }

    [Fact]
    public async Task ThePickedCodecAndResendingGoWithTheOffer()
    {
        using var session = Create(new MediaSettings(), features: ServerFeatures.StreamSettings);

        await session.StartScreenShareAsync(new MonitorVideoInput(1),
            new ScreenShareSettings { Codec = VideoCodec.AV1, IsRtxEnabled = false });

        Assert.Equal(VideoCodec.AV1, _starts[0].Codec);
        Assert.Equal(new OutboundStreamSettings { VideoCodec = WebRTCVideoCodecs.AV1, IsRtxEnabled = false }, _offers[0].Settings);
        Assert.Equal(WebRTCVideoCodecs.AV1, session.GetVideoStream(1, MediaSourceType.Screen).Codec);
        // Nothing is picked for the camera: the one of the session
        Assert.Equal(VideoCodec.VP8, session.GetSendCodec(MediaSourceType.Camera, new ScreenShareSettings()));
    }

    [Fact]
    public async Task AnOlderServerKeepsTheCodecOfTheSession()
    {
        using var session = Create(new MediaSettings(ScreenCodec: WebRTCVideoCodecs.AV1));

        await session.StartScreenShareAsync(new MonitorVideoInput(1), new ScreenShareSettings { Codec = VideoCodec.H264 });

        Assert.Equal(VideoCodec.AV1, _starts[0].Codec);
        Assert.Null(_offers[0].Settings);
    }

    [Fact]
    public async Task AHostThatEncodesItselfFollowsTheSessionUnlessItPicked()
    {
        using var session = Create(new MediaSettings(ScreenCodec: WebRTCVideoCodecs.AV1),
            features: ServerFeatures.StreamSettings);

        await session.StartScreenShareAsync(new EncodedVideoInput(), new ScreenShareSettings());

        Assert.Equal(VideoCodec.AV1, _starts[0].Codec);
    }

    [Fact]
    public async Task AChangeKeepsTheShare_UnlessTheCodecIsAnother()
    {
        using var session = Create(new MediaSettings(), features: ServerFeatures.StreamSettings);
        await session.StartScreenShareAsync(new MonitorVideoInput(1), new ScreenShareSettings());
        var told = new List<string>();
        session.ScreenShareRestarting += _ => told.Add("restarting");
        session.ScreenShareChanged += (_, isSharing) => told.Add(isSharing ? "started" : "stopped");

        await session.ChangeScreenShareAsync(new MonitorVideoInput(2), new ScreenShareSettings { Codec = VideoCodec.H264 });
        Assert.Empty(told);
        Assert.Equal((1, 1), (_replaced, _starts.Count));

        await session.ChangeScreenShareAsync(new MonitorVideoInput(2), new ScreenShareSettings { Codec = VideoCodec.AV1 });
        Assert.Equal((1, 2), (_replaced, _starts.Count));
        Assert.Equal(VideoCodec.AV1, _starts[1].Codec);
        Assert.Equal(["restarting", "stopped", "started"], told);

        await session.StopScreenShareAsync();
        Assert.Equal([true, false], _stops);
    }

    [Fact]
    public void WhatTheDeviceDecodesIsToldWhateverTheSettings()
    {
        using var unknown = Create(new MediaSettings());
        using var session = Create(new MediaSettings(), new NoAv1());

        Assert.Null(unknown.DecodedCodecs);
        Assert.Equal([WebRTCVideoCodecs.VP8, WebRTCVideoCodecs.H264], session.DecodedCodecs);

        PeerModel Peer(params WebRTCVideoCodecs[]? codecs) => new() { UserId = 2, DecodedCodecs = codecs };
        Assert.True(Peer(WebRTCVideoCodecs.H264).CannotDecode(WebRTCVideoCodecs.AV1));
        Assert.False(Peer(WebRTCVideoCodecs.H264).CannotDecode(WebRTCVideoCodecs.H264));
        // One that did not tell, and one that plays nothing at all
        Assert.False(Peer(null).CannotDecode(WebRTCVideoCodecs.AV1));
        Assert.False(Peer().CannotDecode(WebRTCVideoCodecs.AV1));
    }

    private sealed class NoAv1 : IMediaCapabilities
    {
        public bool HasHardwareScreenShareEncoder => false;
        public IReadOnlyList<string> ScreenShareDecoders => [];
        public IReadOnlyList<string> ScreenShareAv1Decoders => [];
        public IReadOnlyList<string> ScreenShareEncoders => [];
        public IReadOnlyList<string> ScreenShareAv1Encoders => [];
        public bool CanCaptureScreenAudio => false;

        public VideoWatchBlock GetWatchBlock(VideoCodec codec, H264Profile profile, VideoSettings settings) =>
            codec == VideoCodec.AV1 ? VideoWatchBlock.NoDecoder : VideoWatchBlock.None;
    }
}
