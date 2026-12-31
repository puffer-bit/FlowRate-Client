using System.Collections.Concurrent;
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
using Shared.Enums.User;
using Shared.Enums.WebRTC;
using Shared.Models.Media;
using Shared.Protocol;
using Xunit;
using Stub = Client.Application.Tests.HybridSessionNodeWaitingTests.Stub;

namespace Client.Application.Tests;

public sealed class CamerasOnDemandTests : IDisposable
{
    private readonly ConcurrentQueue<(int UserId, MediaSourceType Source, bool IsWatching)> _asked = new();
    private readonly ConcurrentQueue<InboundTrack> _registered = new();
    private readonly Dictionary<int, PeerModel> _peers = [];
    private readonly Stub _coordinator;
    private readonly ConcurrentQueue<(int UserId, MediaSourceType Source, double Volume)> _volumes = new();
    private readonly HybridSession _session;
    private (bool Voices, bool Cameras)? _subscription;

    public CamerasOnDemandTests()
        : this([ServerFeatures.CameraOnDemand], UserKind.User)
    {
    }

    private CamerasOnDemandTests(string[] features, UserKind kind)
    {
        var coordinator = DispatchProxy.Create<ICoordinatorSession, Stub>();
        _coordinator = (Stub)(object)coordinator;
        _coordinator.Call = (name, args) => name switch
        {
            "get_CoordinatorModel" => new CoordinatorSessionModel { Features = features },
            nameof(ICoordinatorSession.GetCurrentUser) =>
                new UserModel { Id = 1, CoordinatorInstanceId = "c", Username = "me", Kind = kind },
            nameof(ICoordinatorSession.GetAllHybridSessionPeers) =>
                Task.FromResult(new RequestResult<Dictionary<int, PeerModel>>(_peers)),
            nameof(ICoordinatorSession.SetVideoWatchInHybridSession) =>
                Watch((int)args![1]!, (MediaSourceType)args[2]!, (bool)args[3]!),
            nameof(ICoordinatorSession.SetMediaSubscriptionInHybridSession) => Subscribe((bool)args![1]!, (bool)args[2]!),
            _ => throw new NotSupportedException(name)
        };
        var transport = DispatchProxy.Create<IWebRTCTransport, Stub>();
        ((Stub)(object)transport).Call = (name, args) =>
        {
            if (name == nameof(IWebRTCTransport.RegisterInbound))
                _registered.Enqueue((InboundTrack)args![0]!);
            else if (name == nameof(IWebRTCTransport.SetInboundVolume))
                _volumes.Enqueue(((int)args![0]!, (MediaSourceType)args[1]!, (double)args[2]!));
            return null;
        };
        var factory = DispatchProxy.Create<IWebRTCTransportFactory, Stub>();
        ((Stub)(object)factory).Call = (_, _) => transport;
        var model = new HybridSessionModel
        {
            Id = 7, Name = "room", Capacity = 10, SessionType = SessionType.Hybrid, EngineType = WebRTCEngine.Mediasoup
        };
        _session = new HybridSession(model, coordinator, factory, NullLogger<HybridSession>.Instance,
            capabilities: new NoAv1());
    }

    public void Dispose() => _session.Dispose();

    private Task<RequestResult> Subscribe(bool voices, bool cameras)
    {
        _subscription = (voices, cameras);
        return Task.FromResult(RequestResult.Success);
    }

    private Task<RequestResult<ScreenShareInbounds?>> Watch(int userId, MediaSourceType source, bool isWatching)
    {
        _asked.Enqueue((userId, source, isWatching));
        return Task.FromResult(new RequestResult<ScreenShareInbounds?>(new ScreenShareInbounds(new InboundTrack
        {
            Id = $"camera-{userId}", UserId = userId, SSRC = 5, SourceType = source, MediaType = MediaType.Video,
            MimeType = "video/VP8", PayloadType = 96, ClockRate = 90000
        }, null)));
    }

    private void Announce(int userId, WebRTCVideoCodecs codec = WebRTCVideoCodecs.VP8) =>
        _coordinator.RaiseEvent("HybridSessionUpdated",
            new PeerCameraStartedEvent(7, userId, new VideoStreamInfo { Codec = codec }));

    private void PutCameraOn(int userId) => _peers[userId] = new PeerModel
    {
        UserId = userId, IsCameraActive = true, CameraStream = new VideoStreamInfo { Codec = WebRTCVideoCodecs.VP8 }
    };

    private static async Task Eventually(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The condition did not come true in time");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    private static Task Settle() => Task.Delay(150, TestContext.Current.CancellationToken);

    [Fact]
    public async Task CamerasAlreadyOn_AndLaterOnes_AreAskedForByThemselves()
    {
        PutCameraOn(2);
        // Our own is not received from anyone
        PutCameraOn(1);
        _session.WatchCameras();
        await Eventually(() => _registered.Count == 1);

        Announce(3);
        await Eventually(() => _registered.Count == 2);

        Assert.Equal([(2, MediaSourceType.Camera, true), (3, MediaSourceType.Camera, true)], _asked);
        Assert.True(_session.IsWatchingCamera(2));
        Assert.Equal([2, 3], _session.CameraUsers.Order());
    }

    [Fact]
    public async Task ABlockedUser_IsSilentAndNotWatched_UntilUnblocked()
    {
        _coordinator.BlockedUsers.Add(2);
        PutCameraOn(2);
        PutCameraOn(3);
        _session.WatchCameras();
        await Eventually(() => _registered.Count == 1);
        await Settle();
        Assert.Equal((3, MediaSourceType.Camera, true), Assert.Single(_asked));

        _coordinator.BlockedUsers.Clear();
        _coordinator.BlockedUsers.Add(3);
        _coordinator.RaiseEvent(nameof(ICoordinatorSession.UserRelationsChanged));
        await Eventually(() => _asked.Count == 2);
        Assert.Contains((3, MediaSourceType.Camera, false), _asked);
        Assert.Contains((3, MediaSourceType.Microphone, 0d), _volumes);
        Assert.Contains((3, MediaSourceType.Screen, 0d), _volumes);

        _volumes.Clear();
        _coordinator.BlockedUsers.Clear();
        _coordinator.RaiseEvent(nameof(ICoordinatorSession.UserRelationsChanged));
        await Eventually(() => _asked.Count(item => item == (3, MediaSourceType.Camera, true)) == 2);
        Assert.Contains((3, MediaSourceType.Microphone, 1d), _volumes);
    }

    [Fact]
    public async Task NothingIsAskedForBeforeWeAreConnected()
    {
        Announce(2);
        await Settle();
        Assert.Empty(_asked);

        PutCameraOn(2);
        _session.WatchCameras();
        await Eventually(() => _registered.Count == 1);
        Assert.Single(_asked);
    }

    [Fact]
    public async Task AHiddenCameraIsGivenUp_AndAskedForAgain()
    {
        PutCameraOn(2);
        _session.WatchCameras();
        await Eventually(() => _registered.Count == 1);

        _session.SetCameraWatch(2, false);
        await Eventually(() => _asked.Count == 2);
        _session.SetCameraWatch(2, true);
        await Eventually(() => _asked.Count == 3);

        Assert.Equal([true, false, true], _asked.Select(item => item.IsWatching));
    }

    [Fact]
    public async Task ACameraThisDeviceDoesNotDecode_IsShownButNotAskedFor()
    {
        _session.WatchCameras();
        await Settle();

        Announce(2, WebRTCVideoCodecs.AV1);
        await Eventually(() => _session.CameraUsers.Count == 1);
        await Settle();

        Assert.False(_session.IsWatchingCamera(2));
        Assert.Empty(_asked);
        Assert.Equal(WebRTCVideoCodecs.AV1, _session.GetVideoStream(2, MediaSourceType.Camera).Codec);
    }

    [Fact]
    public async Task ACameraAnnouncedAnew_IsAskedForAgain()
    {
        _session.WatchCameras();
        await Settle();
        Announce(2);
        await Eventually(() => _asked.Count == 1);

        // Its producer was replaced without a stop
        Announce(2);
        await Eventually(() => _asked.Count == 2);

        Assert.All(_asked, item => Assert.True(item.IsWatching));
    }

    [Fact]
    public async Task GivingUpTheCameras_GivesUpEachOfThem_AndNeverAsksForAllAtOnce()
    {
        PutCameraOn(2);
        _session.WatchCameras();
        await Eventually(() => _registered.Count == 1);

        await _session.SetMediaSubscriptionAsync(voices: true, cameras: false);
        await Eventually(() => _asked.Count == 2);
        await _session.SetMediaSubscriptionAsync(voices: true, cameras: true);
        await Eventually(() => _asked.Count == 3);

        Assert.Equal((true, false), _subscription);
        Assert.Equal([true, false, true], _asked.Select(item => item.IsWatching));
    }

    [Theory]
    [InlineData(false, UserKind.User)]
    [InlineData(true, UserKind.Bot)]
    public async Task AnOlderServer_AndABot_AreNotAskedOneByOne(bool hasFeature, UserKind kind)
    {
        using var other = new CamerasOnDemandTests(hasFeature ? [ServerFeatures.CameraOnDemand] : [], kind);
        other.PutCameraOn(2);

        other._session.WatchCameras();
        other.Announce(3);
        await Settle();

        Assert.False(other._session.IsCameraOnDemand);
        Assert.Empty(other._asked);
        Assert.Empty(other._session.CameraUsers);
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
