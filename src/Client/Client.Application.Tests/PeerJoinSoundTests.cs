using System.Reflection;
using Client.Application.Coordinator;
using Client.Application.Sounds;
using Client.Core.Coordinator;
using Client.Core.Sessions.Hybrid;
using Client.Core.Users;
using Client.ViewModels.Sessions.Hybrid;
using Client.ViewModels.Sessions.Hybrid.Events;
using Shared.Enums;
using Shared.Enums.WebRTC;
using Xunit;
using Stub = Client.Application.Tests.HybridSessionNodeWaitingTests.Stub;

namespace Client.Application.Tests;

public sealed class PeerJoinSoundTests
{
    private const int Self = 1;
    private const int Other = 2;
    private const int SessionId = 7;

    private readonly List<SoundEvent> _played = [];
    private readonly HybridPeersVM _peers;

    public PeerJoinSoundTests()
    {
        var coordinator = DispatchProxy.Create<ICoordinatorSession, Stub>();
        ((Stub)(object)coordinator).Call = (name, _) => name switch
        {
            "get_Permissions" => new CoordinatorPermissions([], [], Self),
            nameof(ICoordinatorSession.GetUser) => Task.FromResult<UserModel?>(null),
            _ => throw new NotSupportedException(name)
        };

        var sounds = DispatchProxy.Create<ISoundService, Stub>();
        ((Stub)(object)sounds).Call = (name, args) =>
        {
            Assert.Equal(nameof(ISoundService.Play), name);
            _played.Add((SoundEvent)args![0]!);
            return null;
        };

        var model = new HybridSessionModel
        {
            Id = SessionId, Name = "room", Capacity = 10, SessionType = SessionType.Hybrid,
            EngineType = WebRTCEngine.Mediasoup
        };

        // The connection and the commands take no part in joining and leaving
        _peers = new HybridPeersVM(new HybridSessionContext(model, Self, "c"), coordinator, null!, sounds,
            new HybridSessionBus(), null, null!, null!);
    }

    [Fact]
    public async Task Rejoin_IsSilent()
    {
        await JoinAsync(Other);
        await JoinAsync(Other);
        await JoinAsync(Other);

        Assert.Equal([SoundEvent.Join], _played);
        Assert.Single(_peers.List.Participants);
    }

    [Fact]
    public async Task ComingBackAfterLeaving_IsHeard()
    {
        await JoinAsync(Other);
        await LeaveAsync(Other);
        await JoinAsync(Other);

        Assert.Equal([SoundEvent.Join, SoundEvent.Leave, SoundEvent.Join], _played);
    }

    [Fact]
    public async Task MovedPeer_IsHeardOnce_WhenItsClientJoins()
    {
        await JoinAsync(Other, movedFrom: 5);
        Assert.Empty(_played);

        await JoinAsync(Other);
        await JoinAsync(Other);

        Assert.Equal([SoundEvent.Join], _played);
    }

    [Fact]
    public async Task OwnRejoin_IsSilent()
    {
        await JoinAsync(Self);
        await JoinAsync(Self);

        Assert.Empty(_played);
    }

    private ValueTask JoinAsync(int userId, int? movedFrom = null) => _peers.HandleAsync(
        new PeerJoinedEvent(SessionId, new PeerModel { UserId = userId }, movedFrom), TestContext.Current.CancellationToken);

    private ValueTask LeaveAsync(int userId) =>
        _peers.HandleAsync(new PeerLeftEvent(SessionId, userId), TestContext.Current.CancellationToken);
}
