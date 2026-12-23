using System.Collections.Concurrent;
using System.Reflection;
using Client.Application.Coordinator;
using Client.Application.Ports;
using Client.Core.Coordinator;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Client.Core.Users;
using Client.Application.Sessions.Hybrid;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Enums;
using Shared.Enums.WebRTC;
using Shared.Models.Media;
using Xunit;
using Stub = Client.Application.Tests.HybridSessionNodeWaitingTests.Stub;

namespace Client.Application.Tests;

public sealed class HybridSessionConnectionTests
{
    private const int Self = 1;
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(5);

    private static readonly OutboundTrack VoiceTrack = new()
    {
        Id = "voice", UserId = Self, SSRC = 11, SourceType = MediaSourceType.Microphone,
        MediaType = MediaType.Audio, MimeType = "audio/opus", PayloadType = 111, ClockRate = 48000, Channels = 2
    };

    private static readonly OutboundTrack CameraTrack = new()
    {
        Id = "camera", UserId = Self, SSRC = 12, SourceType = MediaSourceType.Camera,
        MediaType = MediaType.Video, MimeType = "video/H264", PayloadType = 102, ClockRate = 90000
    };

    private static readonly OutboundTrack ScreenTrack = new()
    {
        Id = "screen", UserId = Self, SSRC = 13, SourceType = MediaSourceType.Screen,
        MediaType = MediaType.Video, MimeType = "video/H264", PayloadType = 102, ClockRate = 90000
    };

    /// <summary>A coordinator and a transport that answer as the server and libwebrtc would.</summary>
    private sealed class Server
    {
        public ICoordinatorSession Coordinator { get; } = DispatchProxy.Create<ICoordinatorSession, Stub>();
        public IWebRTCTransport Transport { get; } = DispatchProxy.Create<IWebRTCTransport, Stub>();
        public IWebRTCTransportFactory Factory { get; } = DispatchProxy.Create<IWebRTCTransportFactory, Stub>();
        public ConcurrentQueue<string> Requests { get; } = new();

        // What the transports were told of decoding the pictures, in order
        public ConcurrentQueue<bool> Decoding { get; } = new();

        // Whether the preview of our own outbound track was wanted, by the track, in order
        public ConcurrentQueue<(string Id, bool IsShown)> Previews { get; } = new();
        public HybridSessionPeerState OwnState { get; set; } = HybridSessionPeerState.Connected;
        public ErrorCode? JoinError { get; set; }
        public Permission Granted { get; set; } = Permission.JoinSessions | Permission.Speak;
        public HybridSessionConnectionOptions? Options { get; set; }

        public HybridSessionModel Model { get; } = new()
        {
            Id = 7, Name = "room", Capacity = 10, SessionType = SessionType.Hybrid, EngineType = WebRTCEngine.Mediasoup
        };

        public Server()
        {
            CoordinatorStub.Call = (name, args) =>
            {
                Requests.Enqueue(name);
                return name switch
                {
                    "GetCurrentUser" => new UserModel { Id = Self, CoordinatorInstanceId = "c", Username = "bot" },
                    "get_Permissions" => new CoordinatorPermissions(
                        [new RoleModel(1, "@everyone", null, 0, Granted, true, 0)], [], Self),
                    "get_ConnectionStatus" => CoordinatorState.Connected,
                    nameof(ICoordinatorSession.JoinHybridSession) => Task.FromResult(JoinError is { } error
                        ? new RequestResult<TransportParameters?>(error)
                        : new RequestResult<TransportParameters?>(new TransportParameters("127.0.0.1", 9,
                            new DtlsParameters("auto", [new DtlsFingerprint("sha-256", "00:01")]),
                            new IceParameters("u", "p", [])))),
                    nameof(ICoordinatorSession.GetAllHybridSessionPeers) => Task.FromResult(
                        new RequestResult<Dictionary<int, PeerModel>>(new Dictionary<int, PeerModel>
                        {
                            [Self] = new() { UserId = Self, State = OwnState },
                            [2] = new() { UserId = 2, State = HybridSessionPeerState.Connected }
                        })),
                    nameof(ICoordinatorSession.StartVoiceShareInHybridSession) =>
                        Task.FromResult(new RequestResult<OutboundTrack>(VoiceTrack)),
                    nameof(ICoordinatorSession.StartVideoShareInHybridSession) =>
                        Task.FromResult(new RequestResult<OutboundTrack>(CameraTrack)),
                    nameof(ICoordinatorSession.StartScreenShareInHybridSession) =>
                        Task.FromResult(new RequestResult<ScreenShareOutbounds>(new ScreenShareOutbounds(ScreenTrack, null))),
                    nameof(ICoordinatorSession.StopVoiceShareInHybridSession)
                        or nameof(ICoordinatorSession.StopVideoShareInHybridSession)
                        or nameof(ICoordinatorSession.StopScreenShareInHybridSession)
                        or nameof(ICoordinatorSession.SetMicrophoneMuteInHybridSession)
                        or nameof(ICoordinatorSession.SetSoundMuteInHybridSession)
                        or nameof(ICoordinatorSession.SetAfkInHybridSession)
                        or nameof(ICoordinatorSession.SetMediaSubscriptionInHybridSession)
                        or nameof(ICoordinatorSession.LeaveSession) => Task.FromResult(RequestResult.Success),
                    "get_CoordinatorModel" => null,
                    _ => throw new NotSupportedException(name)
                };
            };

            TransportStub.Call = (name, args) =>
            {
                Requests.Enqueue("transport." + name);

                if (name == nameof(IWebRTCTransport.SetVideoDecoding))
                    Decoding.Enqueue((bool)args![0]!);

                if (name == nameof(IWebRTCTransport.SetOutboundPreviewShown))
                    Previews.Enqueue(((string)args![0]!, (bool)args[1]!));

                return TransportCall(name, args);
            };

            ((Stub)(object)Factory).Call = (_, _) => Transport;
        }

        private static object? TransportCall(string name, object?[]? args) => name switch
            {
                nameof(IWebRTCTransport.Connect) or nameof(IWebRTCTransport.SetOutboundMuted)
                    or nameof(IWebRTCTransport.SwitchOutboundInput)
                    or nameof(IWebRTCTransport.SetAudioReceiving) => true,
                nameof(IWebRTCTransport.StartOutboundsAsync) => Publish((PublishOutbounds)args![1]!),
                "get_ConnectionState" => WebRTCConnectionState.Connected,
                nameof(IWebRTCTransport.WaitUntilConnectedAsync) => Task.FromResult(true),
                nameof(IWebRTCTransport.SetInboundVoiceMuted) or nameof(IWebRTCTransport.StopOutbound)
                    or nameof(IWebRTCTransport.SetInboundVideoPause)
                    or nameof(IWebRTCTransport.SetOutboundVolume) or nameof(IWebRTCTransport.SetVoiceGate)
                    or nameof(IWebRTCTransport.SetOutboundPreviewShown) or nameof(IWebRTCTransport.SetOutboundInput)
                    or nameof(IWebRTCTransport.SetOutboundPreviewHeight)
                    or nameof(IWebRTCTransport.SetInboundVoiceMuted)
                    or nameof(IWebRTCTransport.SetVideoDecoding)
                    or nameof(IDisposable.Dispose) => null,
                _ => throw new NotSupportedException(name)
            };

        public Stub CoordinatorStub => (Stub)(object)Coordinator;
        public Stub TransportStub => (Stub)(object)Transport;

        public int Count(string request) => Requests.Count(item => item == request);

        public async Task<HybridSessionConnection> JoinAsync()
        {
            var session = new HybridSession(Model, Coordinator, Factory, NullLogger<HybridSession>.Instance, false);
            var connection = new HybridSessionConnection(Coordinator, session, Model, options: Options);
            await connection.JoinAsync(TestContext.Current.CancellationToken);
            return connection;
        }

        public void ConnectTransport() =>
            TransportStub.RaiseEvent(nameof(IWebRTCTransport.ConnectionStateChanged), WebRTCConnectionState.Connected);

        private static async Task<IReadOnlyList<OutboundTrack?>> Publish(PublishOutbounds publish) =>
            await publish([new OutboundOffer { Mid = "0", SSRC = 11, Codecs = [] }]) ?? [null];
    }

    private static async Task Eventually(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Soon;

        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The condition did not come true in time");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task PicturesAreDecoded_OnlyWhileAHandlerOfTheDecodedOnesIsThere()
    {
        var server = new Server { Options = new HybridSessionConnectionOptions { DecodesOnlyForHandlers = true } };
        await using var connection = await server.JoinAsync();
        Action<int, RawVideoFrame> screen = (_, _) => { };
        Action<int, RawVideoFrame> camera = (_, _) => { };

        connection.ScreenFrameReady += screen;
        connection.CameraFrameReady += camera;
        connection.ScreenFrameReady -= screen;
        connection.CameraFrameReady -= camera;

        Assert.Equal([false, true, true, true, false], server.Decoding);
    }

    [Fact]
    public async Task ASessionOfTheOwner_KeepsDecodingWhateverTheHandlers()
    {
        var server = new Server();
        await using var connection = await server.JoinAsync();
        Action<int, RawVideoFrame> screen = (_, _) => { };

        connection.ScreenFrameReady += screen;
        connection.ScreenFrameReady -= screen;

        Assert.Empty(server.Decoding);
    }

    [Fact]
    public async Task VoiceAskedBeforeTheTransport_StartsOnceItConnects()
    {
        var server = new Server();
        await using var connection = await server.JoinAsync();

        Assert.True((await connection.StartVoiceAsync(new ToneAudioInput())).IsSuccess);
        Assert.Equal(0, server.Count(nameof(ICoordinatorSession.StartVoiceShareInHybridSession)));

        server.ConnectTransport();
        await connection.WaitUntilReadyAsync(TestContext.Current.CancellationToken);
        await Eventually(() => connection.IsVoiceStarted);

        Assert.Equal(1, server.Count(nameof(ICoordinatorSession.StartVoiceShareInHybridSession)));
        Assert.Equal([Self, 2], connection.Participants.Select(peer => peer.UserId).Order());
    }

    [Fact]
    public async Task WaitingForTheHost_StartsNothing_UntilLetIn()
    {
        var server = new Server { OwnState = HybridSessionPeerState.WaitingForApprove };
        await using var connection = await server.JoinAsync();
        var admissions = new List<bool>();
        connection.AdmissionChanged += admissions.Add;

        await connection.StartVoiceAsync(new ToneAudioInput());
        server.ConnectTransport();
        await Task.Delay(100, TestContext.Current.CancellationToken);

        Assert.False(connection.IsAdmitted);
        Assert.False(connection.IsReady);
        Assert.Equal(0, server.Count(nameof(ICoordinatorSession.StartVoiceShareInHybridSession)));

        server.CoordinatorStub.RaiseEvent(nameof(ICoordinatorSession.HybridSessionPeerStateChanged),
            new PeerStateChangedEvent(server.Model.Id, Self, HybridSessionPeerState.Connected));
        await Eventually(() => connection.IsVoiceStarted);

        Assert.Equal([true], admissions);
    }

    [Fact]
    public async Task MutedVoice_GoesOutMuted_AndUnmutesOnRequest()
    {
        var server = new Server();
        await using var connection = await server.JoinAsync();
        server.ConnectTransport();

        await connection.StartVoiceAsync(new ToneAudioInput(), new HybridVoiceOptions { IsMuted = true });
        Assert.True(connection.IsVoiceStarted);
        Assert.True(connection.IsMicrophoneMuted);

        await connection.SetMicrophoneMutedAsync(false);
        Assert.False(connection.IsMicrophoneMuted);
    }

    [Fact]
    public async Task Kicked_EndsTheConnection_WithoutLeaving()
    {
        var server = new Server();
        var connection = await server.JoinAsync();
        var closed = new TaskCompletionSource<HybridSessionClosed>();
        connection.Closed += value => closed.TrySetResult(value);

        server.CoordinatorStub.RaiseEvent(nameof(ICoordinatorSession.HybridSessionPeerLeft),
            new PeerKickedEvent(server.Model.Id, Self, 2, "spam"));

        var reason = await closed.Task.WaitAsync(Soon, TestContext.Current.CancellationToken);
        Assert.Equal(new HybridSessionClosed(HybridSessionCloseReason.Kicked, 2, "spam"), reason);
        Assert.True(connection.IsClosed);

        // The server took us out already, and disposing after the end does nothing more
        await connection.DisposeAsync();
        Assert.Equal(0, server.Count(nameof(ICoordinatorSession.LeaveSession)));
    }

    [Fact]
    public async Task OtherUserLeaving_IsAParticipantLeft_NotTheEnd()
    {
        var server = new Server();
        await using var connection = await server.JoinAsync();
        var left = new List<int>();
        connection.ParticipantLeft += left.Add;

        server.CoordinatorStub.RaiseEvent(nameof(ICoordinatorSession.HybridSessionPeerLeft),
            new PeerKickedEvent(server.Model.Id, 2, Self, null));

        Assert.Equal([2], left);
        Assert.False(connection.IsClosed);
        Assert.Equal([Self], connection.Participants.Select(peer => peer.UserId));
    }

    [Fact]
    public async Task DeletedSession_EndsTheConnection()
    {
        var server = new Server();
        var connection = await server.JoinAsync();
        var closed = new TaskCompletionSource<HybridSessionClosed>();
        connection.Closed += value => closed.TrySetResult(value);

        server.CoordinatorStub.RaiseEvent(nameof(ICoordinatorSession.HybridSessionDeleted), server.Model.Id);

        Assert.Equal(HybridSessionCloseReason.Deleted,
            (await closed.Task.WaitAsync(Soon, TestContext.Current.CancellationToken)).Reason);
    }

    [Fact]
    public async Task Leaving_TellsTheServer_AndEndsOnce()
    {
        var server = new Server();
        var connection = await server.JoinAsync();
        var closed = new List<HybridSessionClosed>();
        connection.Closed += closed.Add;

        await connection.LeaveAsync();
        await connection.DisposeAsync();

        Assert.Equal(1, server.Count(nameof(ICoordinatorSession.LeaveSession)));
        Assert.Equal([new HybridSessionClosed(HybridSessionCloseReason.Left)], closed);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            connection.WaitUntilReadyAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RefusedJoin_Throws_AndLeavesNoHandlerBehind()
    {
        var server = new Server { JoinError = ErrorCode.SessionFull };

        var exception = await Assert.ThrowsAsync<HybridSessionJoinException>(server.JoinAsync);

        Assert.Equal(ErrorCode.SessionFull, exception.Error);
        Assert.Equal(0, server.Count(nameof(ICoordinatorSession.LeaveSession)));

        // Nothing listens any more: an event of the session reaches no closed connection
        server.CoordinatorStub.RaiseEvent(nameof(ICoordinatorSession.HybridSessionDeleted), server.Model.Id);
    }

    [Fact]
    public async Task LostTransport_BringsTheVoiceBack_OnTheNewOne()
    {
        var server = new Server();
        await using var connection = await server.JoinAsync();
        server.ConnectTransport();
        await connection.StartVoiceAsync(new ToneAudioInput());
        Assert.True(connection.IsVoiceStarted);

        // A replaced node drops the producers: the session rejoins with a new transport, the voice starts on it
        server.CoordinatorStub.Raise(nameof(ICoordinatorSession.HybridSessionNodeChanged),
            new SessionNodeReplacedEvent(server.Model.Id));
        await Eventually(() => server.Count(nameof(ICoordinatorSession.JoinHybridSession)) == 2);
        server.ConnectTransport();

        await Eventually(() => server.Count(nameof(ICoordinatorSession.StartVoiceShareInHybridSession)) == 2);
        await Eventually(() => connection.IsVoiceStarted);
    }

    [Fact]
    public async Task CameraAskedBeforeTheTransport_StartsOnceItConnects_AndComesBackAfterALoss()
    {
        var server = new Server();
        await using var connection = await server.JoinAsync();
        var camera = new RawVideoInput(64, 36);

        Assert.True((await connection.StartCameraAsync(camera, new())).IsSuccess);
        Assert.Equal(0, server.Count(nameof(ICoordinatorSession.StartVideoShareInHybridSession)));

        server.ConnectTransport();
        await Eventually(() => connection.IsCameraStarted);
        Assert.Equal(1, server.Count(nameof(ICoordinatorSession.StartVideoShareInHybridSession)));

        server.CoordinatorStub.Raise(nameof(ICoordinatorSession.HybridSessionNodeChanged),
            new SessionNodeReplacedEvent(server.Model.Id));
        await Eventually(() => server.Count(nameof(ICoordinatorSession.JoinHybridSession)) == 2);
        server.ConnectTransport();

        await Eventually(() => server.Count(nameof(ICoordinatorSession.StartVideoShareInHybridSession)) == 2);
        await Eventually(() => connection.IsCameraStarted);
    }

    [Fact]
    public async Task OwnScreen_IsWatchedAsItsPreview_OnlyWhenAskedFor()
    {
        var server = new Server();
        await using var connection = await server.JoinAsync();
        server.ConnectTransport();
        await connection.WaitUntilReadyAsync(TestContext.Current.CancellationToken);

        // Watching every screen does not make a preview of our own
        connection.WatchesAllScreens = true;
        Assert.True((await connection.StartScreenShareAsync(new RawVideoInput(64, 36), new())).IsSuccess);
        Assert.DoesNotContain((ScreenTrack.Id, true), server.Previews);

        Assert.True((await connection.SetScreenWatchAsync(Self, true)).IsSuccess);
        Assert.Equal((ScreenTrack.Id, true), server.Previews.Last());

        Assert.True((await connection.SetScreenWatchAsync(Self, false)).IsSuccess);
        Assert.Equal((ScreenTrack.Id, false), server.Previews.Last());
    }

    [Fact]
    public async Task AnotherCamera_SwitchesTheRunningOne_AndStopEndsIt()
    {
        var server = new Server();
        await using var connection = await server.JoinAsync();
        server.ConnectTransport();

        var first = new RawVideoInput(64, 36);
        await connection.StartCameraAsync(first, new());
        Assert.True(connection.IsCameraStarted);

        // The same input again changes nothing; another one replaces the picture on the same track
        await connection.StartCameraAsync(first, new());
        Assert.Equal(0, server.Count("transport." + nameof(IWebRTCTransport.SwitchOutboundInput)));
        await connection.StartCameraAsync(new RawVideoInput(32, 18), new());
        Assert.Equal(1, server.Count(nameof(ICoordinatorSession.StartVideoShareInHybridSession)));
        Assert.Equal(1, server.Count("transport." + nameof(IWebRTCTransport.SwitchOutboundInput)));

        Assert.True((await connection.StopCameraAsync()).IsSuccess);
        Assert.False(connection.IsCameraStarted);
        Assert.Equal(1, server.Count(nameof(ICoordinatorSession.StopVideoShareInHybridSession)));
    }

    [Fact]
    public async Task SoundMuteAndAway_AreToldAgain_OnEveryNewTransport()
    {
        var server = new Server();
        await using var connection = await server.JoinAsync();
        server.ConnectTransport();

        Assert.True((await connection.SetSoundMutedAsync(true)).IsSuccess);
        Assert.True((await connection.SetAfkAsync(true, "lunch")).IsSuccess);
        Assert.Equal(1, server.Count(nameof(ICoordinatorSession.SetSoundMuteInHybridSession)));
        Assert.Equal(1, server.Count(nameof(ICoordinatorSession.SetAfkInHybridSession)));
        Assert.True(connection.IsAfk);
        Assert.Equal("lunch", connection.AfkReason);

        server.CoordinatorStub.Raise(nameof(ICoordinatorSession.HybridSessionNodeChanged),
            new SessionNodeReplacedEvent(server.Model.Id));
        await Eventually(() => server.Count(nameof(ICoordinatorSession.JoinHybridSession)) == 2);
        server.ConnectTransport();

        await Eventually(() => server.Count(nameof(ICoordinatorSession.SetSoundMuteInHybridSession)) == 2);
        await Eventually(() => server.Count(nameof(ICoordinatorSession.SetAfkInHybridSession)) == 2);
        Assert.True(connection.Session.IsSoundMuted);
    }

    [Fact]
    public async Task SoundHeardAndPresent_AreNotToldToANewTransport()
    {
        var server = new Server();
        await using var connection = await server.JoinAsync();
        server.ConnectTransport();
        await connection.WaitUntilReadyAsync(TestContext.Current.CancellationToken);
        await connection.SetSoundMutedAsync(false);

        Assert.Equal(0, server.Count(nameof(ICoordinatorSession.SetSoundMuteInHybridSession)));
        Assert.Equal(0, server.Count(nameof(ICoordinatorSession.SetAfkInHybridSession)));
    }

    [Fact]
    public async Task MediaReceiving_IsToldOnce_AndAgainOnEveryNewTransport()
    {
        var server = new Server();
        await using var connection = await server.JoinAsync();
        server.ConnectTransport();

        Assert.True((await connection.SetMediaReceivingAsync(voices: true, cameras: false)).IsSuccess);
        await connection.SetMediaReceivingAsync(voices: true, cameras: false);
        Assert.Equal(1, server.Count(nameof(ICoordinatorSession.SetMediaSubscriptionInHybridSession)));

        server.CoordinatorStub.Raise(nameof(ICoordinatorSession.HybridSessionNodeChanged),
            new SessionNodeReplacedEvent(server.Model.Id));
        await Eventually(() => server.Count(nameof(ICoordinatorSession.JoinHybridSession)) == 2);
        server.ConnectTransport();

        await Eventually(() => server.Count(nameof(ICoordinatorSession.SetMediaSubscriptionInHybridSession)) == 2);
    }

    [Fact]
    public async Task MediaReceiving_NotAsked_IsNotTold()
    {
        var server = new Server();
        await using var connection = await server.JoinAsync();
        server.ConnectTransport();
        await connection.WaitUntilReadyAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, server.Count(nameof(ICoordinatorSession.SetMediaSubscriptionInHybridSession)));
    }

    [Fact]
    public async Task WithoutTheRightToSpeak_TheVoiceWaits_AndStartsOnceGranted()
    {
        var server = new Server { Granted = Permission.JoinSessions };
        await using var connection = await server.JoinAsync();
        server.ConnectTransport();

        await connection.StartVoiceAsync(new ToneAudioInput());
        Assert.False(connection.IsVoiceStarted);
        Assert.Equal(0, server.Count(nameof(ICoordinatorSession.StartVoiceShareInHybridSession)));

        server.Granted = Permission.JoinSessions | Permission.Speak;
        server.CoordinatorStub.RaiseEvent(nameof(ICoordinatorSession.PermissionsChanged), server.Coordinator.Permissions);

        await Eventually(() => connection.IsVoiceStarted);
    }

    [Fact]
    public async Task AnotherDevice_IsSwitchedOnTheRunningVoice_KeepingTheMute()
    {
        var server = new Server();
        await using var connection = await server.JoinAsync();
        server.ConnectTransport();

        await connection.StartVoiceAsync(new DeviceAudioInput("first"), new HybridVoiceOptions { IsMuted = true });
        Assert.True(connection.IsMicrophoneMuted);

        await connection.ChangeVoiceAsync(new DeviceAudioInput("second"), new HybridVoiceOptions());

        Assert.Equal(1, server.Count(nameof(ICoordinatorSession.StartVoiceShareInHybridSession)));
        Assert.Equal(0, server.Count(nameof(ICoordinatorSession.StopVoiceShareInHybridSession)));
        Assert.Equal(1, server.Count("transport." + nameof(IWebRTCTransport.SetOutboundInput)));
        Assert.True(connection.IsMicrophoneMuted);
    }

    [Fact]
    public async Task WithoutLeavingOnClose_DisposingTellsTheServerNothing()
    {
        var server = new Server { Options = new HybridSessionConnectionOptions { LeavesOnClose = false } };
        var connection = await server.JoinAsync();

        await connection.DisposeAsync();

        Assert.True(connection.IsClosed);
        Assert.Equal(0, server.Count(nameof(ICoordinatorSession.LeaveSession)));
    }
}
