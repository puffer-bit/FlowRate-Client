using System.Collections.Concurrent;
using System.Reflection;
using Client.Application.Coordinator;
using Client.Application.Ports;
using Client.Application.Sessions.Hybrid;
using Client.Core.Coordinator;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Client.Core.Users;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Enums;
using Shared.Enums.WebRTC;
using Shared.Models.DataTransferObjects;
using Shared.Models.Media;
using Shared.Protocol;
using Xunit;
using Stub = Client.Application.Tests.HybridSessionNodeWaitingTests.Stub;

namespace Client.Application.Tests;

/// <summary>The voice outlives the connection to the server and returns to its place in the session.</summary>
public sealed class HybridSessionResumeTests
{
    private const int Self = 1;
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(5);

    private static readonly OutboundTrack VoiceTrack = new()
    {
        Id = "voice", UserId = Self, SSRC = 11, SourceType = MediaSourceType.Microphone,
        MediaType = MediaType.Audio, MimeType = "audio/opus", PayloadType = 111, ClockRate = 48000, Channels = 2
    };

    private static readonly OutboundTrack ScreenTrack = new()
    {
        Id = "screen", UserId = Self, SSRC = 13, SourceType = MediaSourceType.Screen,
        MediaType = MediaType.Video, MimeType = "video/H264", PayloadType = 102, ClockRate = 90000
    };

    private static InboundTrack VoiceOf(int userId, string id) => new()
    {
        Id = id, UserId = userId, SSRC = (uint)(100 + userId), SourceType = MediaSourceType.Microphone,
        MediaType = MediaType.Audio, MimeType = "audio/opus", PayloadType = 111, ClockRate = 48000, Channels = 2
    };

    private static PeerModel Peer(int userId, bool isMuted = false, bool isSharing = false) => new()
    {
        UserId = userId, State = HybridSessionPeerState.Connected, IsMicrophoneMuted = isMuted,
        IsScreenShareActive = isSharing
    };

    private sealed class Server
    {
        private int _transports;

        public ICoordinatorSession Coordinator { get; } = DispatchProxy.Create<ICoordinatorSession, Stub>();
        public ConcurrentQueue<string> Requests { get; } = new();
        public ConcurrentQueue<string> Epochs { get; } = new();
        public ConcurrentQueue<bool> Mutes { get; } = new();
        public ConcurrentQueue<string> Registered { get; } = new();
        public Stub Transport { get; private set; } = null!;
        public int Transports => _transports;
        public CoordinatorState Status { get; private set; } = CoordinatorState.Connected;
        public string[] Features { get; init; } = [ServerFeatures.SessionResume];

        /// <summary>The answers to the resumes, in order; null accepts, and so does every later one.</summary>
        public ConcurrentQueue<ErrorCode?> ResumeAnswers { get; } = new();

        public HybridSessionSnapshot Snapshot { get; set; } = new(
            new Dictionary<int, PeerModel> { [Self] = Peer(Self), [2] = Peer(2) }, [], [VoiceTrack]);

        /// <summary>Set for a session that carries a chat call.</summary>
        public Guid? CallId { get; init; }

        /// <summary>How the call is by the time we enter it again.</summary>
        public ChatCallState CallState { get; set; } = ChatCallState.Active;

        private HybridSessionModel Model => new()
        {
            Id = 7, Name = "room", Capacity = 10, SessionType = SessionType.Hybrid, EngineType = WebRTCEngine.Mediasoup,
            CallId = CallId
        };

        private Stub CoordinatorStub => (Stub)(object)Coordinator;

        public Server()
        {
            CoordinatorStub.Call = (name, args) =>
            {
                Requests.Enqueue(name);

                if (name == nameof(ICoordinatorSession.SetMicrophoneMuteInHybridSession))
                    Mutes.Enqueue((bool)args![1]!);

                return name switch
                {
                    "GetCurrentUser" => new UserModel { Id = Self, CoordinatorInstanceId = "c", Username = "bot" },
                    "get_Permissions" => new CoordinatorPermissions([new RoleModel(1, "@everyone", null, 0,
                        Permission.JoinSessions | Permission.Speak | Permission.ShareVideo, true, 0)], [], Self),
                    "get_ConnectionStatus" => Status,
                    "get_CoordinatorModel" => new CoordinatorSessionModel { Id = "c", Name = "Test", Features = Features },
                    nameof(ICoordinatorSession.JoinHybridSession) => Task.FromResult(
                        new RequestResult<TransportParameters?>(new TransportParameters("127.0.0.1", 9,
                            new DtlsParameters("auto", []), new IceParameters("u", "p", [])))),
                    nameof(ICoordinatorSession.ChangeChatCall) => Task.FromResult(new RequestResult<ChatCallDTO>(
                        new ChatCallDTO((Guid)args![1]!, 7, 2, CallState, null, DateTimeOffset.UtcNow, null, [], true, null))),
                    nameof(ICoordinatorSession.ResumeHybridSession) => Resume((string)args![1]!,
                        (Action<HybridSessionSnapshot>)args[2]!),
                    nameof(ICoordinatorSession.GetAllHybridSessionPeers) => GetPeers(
                        (Action<IReadOnlyDictionary<int, PeerModel>>?)args![1]),
                    nameof(ICoordinatorSession.StartVoiceShareInHybridSession) =>
                        Task.FromResult(new RequestResult<OutboundTrack>(VoiceTrack)),
                    nameof(ICoordinatorSession.StartScreenShareInHybridSession) =>
                        Task.FromResult(new RequestResult<ScreenShareOutbounds>(new ScreenShareOutbounds(ScreenTrack, null))),
                    _ when ((MethodInfo?)typeof(ICoordinatorSession).GetMethod(name))?.ReturnType == typeof(Task<RequestResult>) =>
                        Task.FromResult(Status == CoordinatorState.Connected ? RequestResult.Success : ErrorCode.TimedOut),
                    _ => throw new NotSupportedException(name)
                };
            };
        }

        private Task<RequestResult> Resume(string epoch, Action<HybridSessionSnapshot> received)
        {
            Epochs.Enqueue(epoch);

            if (ResumeAnswers.TryDequeue(out var answer) && answer is { } error)
                return Task.FromResult<RequestResult>(error);

            received(Snapshot);
            return Task.FromResult(RequestResult.Success);
        }

        private Task<RequestResult<Dictionary<int, PeerModel>>> GetPeers(
            Action<IReadOnlyDictionary<int, PeerModel>>? received)
        {
            var peers = Snapshot.Peers.ToDictionary(pair => pair.Key, pair => pair.Value.Copy());
            received?.Invoke(peers);
            return Task.FromResult(new RequestResult<Dictionary<int, PeerModel>>(peers));
        }

        private IWebRTCTransport CreateTransport()
        {
            var transport = DispatchProxy.Create<IWebRTCTransport, Stub>();
            Interlocked.Increment(ref _transports);
            Transport = (Stub)(object)transport;
            Transport.Call = (name, args) =>
            {
                Requests.Enqueue("transport." + name);

                if (name == nameof(IWebRTCTransport.RegisterInbound))
                    Registered.Enqueue(((InboundTrack)args![0]!).Id);

                return name switch
                {
                    "get_ConnectionState" => WebRTCConnectionState.Connected,
                    nameof(IWebRTCTransport.StartOutboundsAsync) => Publish((PublishOutbounds)args![1]!),
                    nameof(IWebRTCTransport.WaitUntilConnectedAsync) => Task.FromResult(true),
                    _ when typeof(IWebRTCTransport).GetMethod(name)?.ReturnType == typeof(bool) => true,
                    _ => null
                };
            };
            return transport;
        }

        private static async Task<IReadOnlyList<OutboundTrack?>> Publish(PublishOutbounds publish) =>
            await publish([new OutboundOffer { Mid = "0", SSRC = 11, Codecs = [] }]) ?? [null];

        public int Count(string request) => Requests.Count(item => item == request);

        public int Joins => Count(nameof(ICoordinatorSession.JoinHybridSession));

        /// <summary>Joined, with the microphone on and the transport up.</summary>
        public async Task<HybridSessionConnection> JoinAsync()
        {
            var factory = DispatchProxy.Create<IWebRTCTransportFactory, Stub>();
            ((Stub)(object)factory).Call = (_, _) => CreateTransport();
            var model = Model;
            var session = new HybridSession(model, Coordinator, factory, NullLogger<HybridSession>.Instance, false);
            var connection = new HybridSessionConnection(Coordinator, session, model);
            await connection.JoinAsync(TestContext.Current.CancellationToken);
            await connection.StartVoiceAsync(new ToneAudioInput());
            Transport.RaiseEvent(nameof(IWebRTCTransport.ConnectionStateChanged), WebRTCConnectionState.Connected);
            await Eventually(() => connection is { IsVoiceStarted: true, IsMicrophoneMuted: false });
            return connection;
        }

        public void Lose() => ChangeStatus(CoordinatorState.Reconnecting);

        public void Return() => ChangeStatus(CoordinatorState.Connected);

        private void ChangeStatus(CoordinatorState status)
        {
            Status = status;
            CoordinatorStub.RaiseEvent(nameof(ICoordinatorSession.StateChanged), status);
        }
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
    public async Task LostServer_LeavesTheTransportAlone_AndIsReturnedToOnIt()
    {
        var server = new Server();
        await using var connection = await server.JoinAsync();
        var epoch = connection.Session.ClientEpoch;
        var states = new ConcurrentQueue<HybridSessionState>();
        connection.StateChanged += states.Enqueue;

        server.Lose();
        Assert.True(connection.IsServerAway);
        Assert.True(connection.IsVoiceStarted);
        Assert.Equal(HybridSessionState.Connected, connection.State);

        server.Return();
        await Eventually(() => !connection.IsServerAway);

        Assert.Equal([epoch], server.Epochs);
        Assert.Equal(1, server.Joins);
        Assert.Equal(1, server.Transports);
        Assert.False(connection.IsMicrophoneMuted);
        Assert.DoesNotContain(HybridSessionState.Reconnecting, states);
    }

    [Fact]
    public async Task Snapshot_BringsTheVoicesAndThePeersInStep()
    {
        var server = new Server();
        await using var connection = await server.JoinAsync();
        var joined = new ConcurrentQueue<int>();
        var left = new ConcurrentQueue<int>();
        connection.ParticipantJoined += peer => joined.Enqueue(peer.UserId);
        connection.ParticipantLeft += left.Enqueue;

        server.Lose();
        server.Snapshot = new HybridSessionSnapshot(
            new Dictionary<int, PeerModel> { [Self] = Peer(Self), [3] = Peer(3, isSharing: true) },
            [VoiceOf(3, "voice-3")], [VoiceTrack]);
        server.Return();
        await Eventually(() => !connection.IsServerAway && !left.IsEmpty);

        Assert.Equal([3], joined);
        Assert.Equal([2], left);
        Assert.Equal(["voice-3"], server.Registered);
        Assert.Equal([3], connection.SharingUsers);

        // Gone by the next time: its track goes with it
        server.Lose();
        server.Snapshot = server.Snapshot with { Peers = new Dictionary<int, PeerModel> { [Self] = Peer(Self) }, Inbounds = [] };
        server.Return();
        await Eventually(() => !connection.IsServerAway && left.Count == 2);

        Assert.Equal(1, server.Count("transport." + nameof(IWebRTCTransport.UnregisterAllUserInbounds)));
        Assert.Empty(connection.SharingUsers);
    }

    [Theory]
    [InlineData(ErrorCode.Conflict)]
    [InlineData(ErrorCode.UnsupportedRequest)]
    [InlineData(ErrorCode.NotMember)]
    public async Task RefusedResume_JoinsAgainOnce(ErrorCode error)
    {
        var server = new Server();
        await using var connection = await server.JoinAsync();
        server.ResumeAnswers.Enqueue(error);

        server.Lose();
        server.Return();
        await Eventually(() => server.Joins == 2 && connection.State == HybridSessionState.Connected
                                                 && connection is { IsServerAway: false, IsVoiceStarted: true });

        Assert.Single(server.Epochs);
        Assert.Equal(2, server.Transports);
        Assert.False(connection.IsMicrophoneMuted);
    }

    [Fact]
    public async Task Call_IsReturnedToOnTheSameTransport()
    {
        var server = new Server { CallId = Guid.NewGuid() };
        await using var connection = await server.JoinAsync();

        server.Lose();
        Assert.True(connection.IsServerAway);
        server.Return();
        await Eventually(() => !connection.IsServerAway);

        Assert.Equal(1, server.Joins);
        Assert.Equal(1, server.Transports);
        Assert.Equal(0, server.Count(nameof(ICoordinatorSession.ChangeChatCall)));
    }

    [Fact]
    public async Task CallWhosePlaceIsGone_IsEnteredAgain()
    {
        var server = new Server { CallId = Guid.NewGuid() };
        await using var connection = await server.JoinAsync();
        server.ResumeAnswers.Enqueue(ErrorCode.NotMember);

        server.Lose();
        server.Return();
        await Eventually(() => server.Joins == 2 && connection.State == HybridSessionState.Connected);

        Assert.Equal(1, server.Count(nameof(ICoordinatorSession.ChangeChatCall)));
    }

    [Theory]
    [InlineData(ErrorCode.SessionNotFound, 1)]
    [InlineData(ErrorCode.CallAnsweredElsewhere, 0)]
    public async Task CallThatEndedOrWentToAnotherDevice_IsNotJoined(ErrorCode error, int entries)
    {
        var server = new Server { CallId = Guid.NewGuid(), CallState = ChatCallState.Ended };
        await using var connection = await server.JoinAsync();
        server.ResumeAnswers.Enqueue(error);

        server.Lose();
        server.Return();
        await Eventually(() => connection.State == HybridSessionState.Failed);

        Assert.Equal(1, server.Joins);
        Assert.Equal(entries, server.Count(nameof(ICoordinatorSession.ChangeChatCall)));
    }

    [Fact]
    public async Task UnansweredResume_IsAskedAgain()
    {
        var server = new Server();
        await using var connection = await server.JoinAsync();
        server.ResumeAnswers.Enqueue(ErrorCode.TimedOut);

        server.Lose();
        server.Return();
        await Eventually(() => !connection.IsServerAway);

        Assert.Equal(2, server.Epochs.Count);
        Assert.Equal(1, server.Joins);
    }

    [Fact]
    public async Task MutedWhileTheServerIsAway_IsToldOnReturn()
    {
        var server = new Server();
        await using var connection = await server.JoinAsync();
        server.Lose();
        server.Mutes.Clear();

        Assert.True((await connection.SetMicrophoneMutedAsync(true)).IsSuccess);
        Assert.True((await connection.SetSoundMutedAsync(true)).IsSuccess);
        Assert.True(connection.IsMicrophoneMuted);
        Assert.Empty(server.Mutes);

        server.Return();
        await Eventually(() => server.Count(nameof(ICoordinatorSession.SetSoundMuteInHybridSession)) == 1);

        Assert.Equal([true], server.Mutes);
        Assert.True(connection.IsMicrophoneMuted);
    }

    [Fact]
    public async Task UnmutedWhileTheServerIsAway_WaitsForIt()
    {
        var server = new Server();
        server.Snapshot = server.Snapshot with { Peers = new Dictionary<int, PeerModel> { [Self] = Peer(Self, isMuted: true) } };
        await using var connection = await server.JoinAsync();
        await connection.SetMicrophoneMutedAsync(true);
        server.Lose();
        server.Mutes.Clear();

        Assert.Equal(ErrorCode.NotConnected, (await connection.SetMicrophoneMutedAsync(false)).Error);
        Assert.True(connection.IsMicrophoneMuted);
        Assert.True(connection.IsUnmutePending);

        server.Return();
        await Eventually(() => !connection.IsMicrophoneMuted);

        Assert.Equal([false], server.Mutes);
        Assert.False(connection.IsUnmutePending);
    }

    [Fact]
    public async Task TrackTheServerLost_StartsAgain()
    {
        var server = new Server();
        await using var connection = await server.JoinAsync();
        server.Lose();
        server.Snapshot = server.Snapshot with { Outbounds = [] };

        server.Return();
        await Eventually(() => server.Count(nameof(ICoordinatorSession.StartVoiceShareInHybridSession)) == 2
                               && connection.IsVoiceStarted);

        Assert.Equal(1, server.Joins);
    }

    [Fact]
    public async Task ScreenWhileTheServerIsAway_StopsButDoesNotStart()
    {
        var server = new Server();
        await using var connection = await server.JoinAsync();
        var input = new RawVideoInput(64, 36);
        Assert.True((await connection.StartScreenShareAsync(input, new ScreenShareSettings())).IsSuccess);
        server.Snapshot = server.Snapshot with { Outbounds = [VoiceTrack, ScreenTrack] };
        server.Lose();

        await connection.StopScreenShareAsync();
        Assert.False(connection.IsScreenShareStarted);
        Assert.Equal(ErrorCode.NotConnected, (await connection.StartScreenShareAsync(input, new ScreenShareSettings())).Error);

        var stops = server.Count(nameof(ICoordinatorSession.StopScreenShareInHybridSession));
        server.Return();
        await Eventually(() => server.Count(nameof(ICoordinatorSession.StopScreenShareInHybridSession)) == stops + 1);
        Assert.Equal(1, server.Count(nameof(ICoordinatorSession.StartScreenShareInHybridSession)));
    }

    [Fact]
    public async Task LeftWhileTheServerIsAway_AsksForTheLeave()
    {
        var server = new Server();
        var connection = await server.JoinAsync();
        server.Lose();

        await connection.LeaveAsync();
        Assert.Equal(1, server.Count(nameof(ICoordinatorSession.LeaveSession)));

        server.Return();
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Empty(server.Epochs);
    }

    [Fact]
    public async Task ServerWithoutTheFeature_IsNeverAskedToResume()
    {
        var server = new Server { Features = [] };
        await using var connection = await server.JoinAsync();

        server.Lose();
        Assert.False(connection.Session.IsResumable);
        Assert.False(connection.IsServerAway);

        server.Return();
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Empty(server.Epochs);
        Assert.Equal(1, server.Joins);
    }
}
