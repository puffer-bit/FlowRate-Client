using System.Reflection;
using Avalonia;
using Client.Api.Mappers;
using Client.Application.Coordinator;
using Client.Application.Coordinator.Users;
using Client.Application.Ports.Repositories;
using Client.Application.Sessions.Hybrid;
using Client.Avalonia.Controls.Drawing;
using Client.Core.Coordinator;
using Client.Core.Sessions.Hybrid;
using Client.Core.Users;
using Client.ViewModels.Sessions.Hybrid;
using Client.ViewModels.Sessions.Hybrid.Events;
using Client.ViewModels.Sessions.List;
using Shared.Enums;
using Shared.Enums.WebRTC;
using Shared.Models.Media;
using Shared.Models.Notifications.SessionInfo;
using Shared.Validation;
using Xunit;
using ManualTime = Client.Application.Tests.HiddenVideoPausesTests.ManualTime;
using Stub = Client.Application.Tests.HybridSessionNodeWaitingTests.Stub;

namespace Client.Application.Tests;

/// <summary>Drawing of the viewers on a shared screen: what is sent, who may draw, and who was forbidden to.</summary>
public sealed class ScreenDrawingTests
{
    private const int Self = 1;
    private const int Sharer = 2;
    private const int Viewer = 3;
    private const int SessionId = 7;

    [Fact]
    public void PointsOfALineAreSentTogether()
    {
        var time = new ManualTime();
        var sent = new List<ScreenStrokePart>();
        using var writer = new StrokeWriter(sent.Add, time);

        var id = writer.Begin();
        writer.Add(0, 0);
        writer.Add(0.1, 0);
        Assert.Empty(sent);

        time.Advance(TimeSpan.FromMilliseconds(50));
        Assert.Equal(2, Assert.Single(sent).Points.Count);

        writer.Add(0.2, 0);
        writer.End();

        Assert.Equal([id, id], sent.Select(part => part.StrokeId));
        // One point alone would be a mark for whoever has not seen the beginning
        Assert.Equal([0.1, 0.2], sent[1].Points.Select(point => point.X));
        Assert.Equal(TimeSpan.FromMilliseconds(50), sent[1].Points[1].Time);
    }

    [Fact]
    public void AFastMouseStillFitsOneMessage()
    {
        var sent = new List<ScreenStrokePart>();
        using var writer = new StrokeWriter(sent.Add, new ManualTime());

        writer.Begin();
        for (var i = 0; i <= 100; i++)
            writer.Add(i / 100.0, 0);
        writer.End();

        var points = Assert.Single(sent).Points;
        Assert.Equal(Limits.StrokePointsMaxCount, points.Count);
        Assert.Equal((0, 1), (points[0].X, points[^1].X));
    }

    [Fact]
    public void AMarkIsALineOfOnePointWithItsOwnNumber()
    {
        var sent = new List<ScreenStrokePart>();
        using var writer = new StrokeWriter(sent.Add, new ManualTime());

        var line = writer.Begin();
        writer.Add(0, 0);
        writer.Add(1, 1);
        writer.End();
        writer.Mark(0.5, 0.5);

        Assert.Equal(2, sent.Count);
        Assert.Single(sent[1].Points);
        Assert.NotEqual(line, sent[1].StrokeId);
    }

    [Fact]
    public void ARequestIsValidWhateverIsDrawnAndComesBackTheSame()
    {
        var part = new ScreenStrokePart(4, [new(-1, 0.25, TimeSpan.FromDays(1)), new(0.5, 7, TimeSpan.FromMilliseconds(20))]);

        var request = part.ToRequest(SessionId, Sharer);

        Assert.True(MessageValidator.TryValidate(request, out var errors), string.Join("; ", errors));
        Assert.Equal([0, 2500, Limits.StrokeTimeMaxMs, 5000, 10000, 20], request.Points);

        var drawn = Assert.IsType<ScreenDrawnEvent>(CoordinatorEventMapper.ToEvent(
            new HybridSessionDrawnNotification(SessionId, Sharer, Viewer, 4, request.Points)));
        Assert.Equal((Sharer, Viewer, 4), (drawn.SharerUserId, drawn.UserId, drawn.Part.StrokeId));
        Assert.Equal(new DrawnPoint(0.5, 1, TimeSpan.FromMilliseconds(20)), drawn.Part.Points[1]);
    }

    [Fact]
    public void AccessFollowsTheSharerAndEndsWithTheShare()
    {
        var access = new ScreenDrawingAccess(SessionId);
        // Came before the list of the peers, which does not know of it yet
        access.Apply(new PeerScreenDrawingForbiddenEvent(SessionId, Sharer, true));
        access.LoadSnapshot([new PeerModel { UserId = Sharer, IsScreenDrawingAllowed = true }]);
        Assert.True(access.IsAllowedBy(Sharer));
        Assert.True(access.IsForbiddenBy(Sharer));

        access.Apply(Stopped(isRestarting: true));
        Assert.True(access.IsAllowedBy(Sharer));

        access.Apply(Stopped(isRestarting: false));
        Assert.False(access.IsAllowedBy(Sharer));
        Assert.False(access.IsForbiddenBy(Sharer));

        access.Apply(new PeerScreenDrawingChangedEvent(SessionId + 1, Sharer, true));
        Assert.False(access.IsAllowedBy(Sharer));
        access.Apply(new PeerScreenDrawingChangedEvent(SessionId, Sharer, true));
        Assert.True(access.IsAllowedBy(Sharer));

        access.Apply(new PeerJoinedEvent(SessionId, new PeerModel { UserId = Sharer }));
        Assert.False(access.IsAllowedBy(Sharer));

        static PeerTrackStoppedEvent Stopped(bool isRestarting) =>
            new(SessionId, Sharer, MediaType.Video, MediaSourceType.Screen, isRestarting);
    }

    [Fact]
    public Task ThePencilIsTakenAwayWithThePermission() => TestUiThread.RunAsync(() =>
    {
        var sent = new List<ScreenStrokePart>();
        var drawn = new List<(StrokePart Part, bool IsOwn)>();
        var cleared = 0;
        var removed = new List<int>();
        using var drawing = new StreamDrawingVM(Self, false, sent.Add);
        drawing.Drawn += (part, isOwn) => drawn.Add((part, isOwn));
        drawing.Cleared += () => cleared++;
        drawing.AuthorRemoved += removed.Add;

        // Nobody lets us
        drawing.ToggleCommand.Execute().Subscribe();
        Assert.False(drawing.IsPencilOn);
        Assert.False(drawing.HasButton);

        drawing.SetAccess(isAllowed: true, isForbidden: false);
        drawing.ToggleCommand.Execute().Subscribe();
        Assert.True(drawing.IsPencilOn);
        drawing.Mark(new Point(0.5, 0.5));
        Assert.True(Assert.Single(drawn).IsOwn);
        Assert.Single(sent);

        drawing.SetAccess(isAllowed: true, isForbidden: true);
        Assert.False(drawing.IsPencilOn);
        Assert.True(drawing.HasButton);
        Assert.Equal([Self], removed);
        drawing.Mark(new Point(0.5, 0.5));
        Assert.Single(sent);

        // The others draw on, and we see it
        drawing.Receive(Viewer, "Viewer", new ScreenStrokePart(1, [new(0, 0, TimeSpan.Zero)]));
        Assert.Equal(DrawingPalette.ColorOf(Viewer), drawn[^1].Part.Color);

        drawing.SetAccess(isAllowed: false, isForbidden: false);
        Assert.Equal(1, cleared);
        drawing.Receive(Viewer, "Viewer", new ScreenStrokePart(2, [new(0, 0, TimeSpan.Zero)]));
        Assert.Equal(2, drawn.Count);
    });

    [Fact]
    public Task OurOwnLineIsALineAndNotAMarkAtEveryPoint() => TestUiThread.RunAsync(() =>
    {
        var shown = new ViewerDrawings();
        using var drawing = new StreamDrawingVM(Self, false, _ => { });
        drawing.Drawn += shown.Show;
        drawing.SetAccess(isAllowed: true, isForbidden: false);
        drawing.ToggleCommand.Execute().Subscribe();

        drawing.Mark(new Point(0.5, 0.5));
        Assert.Equal(0, shown.StrokesCount);

        drawing.Begin();
        for (var i = 0; i < 5; i++)
            drawing.Add(new Point(i / 10.0, 0));
        drawing.End();
        Assert.Equal(1, shown.StrokesCount);

        shown.Clear();
        Assert.True(shown.IsEmpty);
        drawing.Receive(Viewer, "Viewer", new ScreenStrokePart(1, [new(0, 0, TimeSpan.Zero)]));
        Assert.Equal(0, shown.StrokesCount);
        Assert.False(shown.IsEmpty);
    });

    [Fact]
    public Task TheServerIsToldOfEveryChangeAndBansAreRemembered() => TestUiThread.RunAsync(() =>
    {
        var told = new List<(bool IsAllowed, int[] Forbidden)>();
        var repository = new MemoryDrawing { Forbidden = { Viewer } };
        using var drawing = Create(repository, told);
        var removed = new List<int>();
        drawing.Own.AuthorRemoved += removed.Add;

        // Off until the user lets them
        drawing.CanHostShow = true;
        drawing.CanShow = true;
        Assert.True(drawing.IsSupported);
        Assert.False(told[^1].IsAllowed);

        drawing.ToggleCommand.Execute().Subscribe();
        Assert.Equal((true, 1), (told[^1].IsAllowed, told[^1].Forbidden.Length));
        Assert.Equal(Viewer, told[^1].Forbidden[0]);
        Assert.True(repository.CanDraw);
        Assert.True(drawing.Own.IsAllowed);

        // A window instead of the monitor: the choice stays, but there is nowhere to draw
        drawing.CanShow = false;
        Assert.False(told[^1].IsAllowed);
        Assert.True(drawing.IsAllowed);
        Assert.False(drawing.Own.HasButton);
        Assert.True(repository.CanDraw);
    });

    [Fact]
    public Task TheMenuOfAMemberForbidsThemAlone() => TestUiThread.RunAsync(() =>
    {
        var told = new List<(bool IsAllowed, int[] Forbidden)>();
        var repository = new MemoryDrawing();
        using var drawing = Create(repository, told, out var peers);
        var removed = new List<int>();
        drawing.Own.AuthorRemoved += removed.Add;
        var list = CreateList();
        list.AddPeerToSession(new PeerModel { UserId = Self });
        list.AddPeerToSession(new PeerModel { UserId = Viewer });
        peers.PeerList = list;
        var viewer = list.Peers.Single(peer => peer.PeerData.UserId == Viewer);
        Assert.False(viewer.CanForbidDrawing);

        drawing.CanHostShow = true;
        drawing.CanShow = true;
        drawing.ToggleCommand.Execute().Subscribe();
        Assert.True(viewer.CanForbidDrawing);
        Assert.False(list.Peers.Single(peer => peer.PeerData.UserId == Self).CanForbidDrawing);

        viewer.ToggleDrawing();
        Assert.True(viewer.IsDrawingForbidden);
        Assert.Equal([Viewer], removed);
        Assert.Equal([Viewer], told[^1].Forbidden);
        Assert.True(told[^1].IsAllowed);
        Assert.Equal([Viewer], repository.Forbidden);

        // Left and came back
        list.RemovePeerFromSession(Viewer);
        list.AddPeerToSession(new PeerModel { UserId = Viewer });
        viewer = list.Peers.Single(peer => peer.PeerData.UserId == Viewer && !peer.IsLeaving);
        Assert.True(viewer.IsDrawingForbidden);

        viewer.ToggleDrawing();
        Assert.False(viewer.IsDrawingForbidden);
        Assert.Empty(told[^1].Forbidden);
        Assert.Empty(repository.Forbidden);
    });

    private static HybridSessionVM CreateList()
    {
        var playback = DispatchProxy.Create<IPeerPlaybackService, Stub>();
        ((Stub)(object)playback).Call = (name, _) => name == nameof(IPeerPlaybackService.Get) ? PeerPlayback.Default : null;
        // No commands are run here
        return new HybridSessionVM(Model(), Self, playback, new ScreenWatchService(), new PeerStatsService(), null!, null!,
            null!, null!, null!, null!, null!, null!, null!, null!);
    }

    private static HybridSessionModel Model() => new()
    {
        Id = SessionId, Name = "room", Capacity = 10, SessionType = SessionType.Hybrid, EngineType = WebRTCEngine.Mediasoup
    };

    private static HybridDrawingVM Create(MemoryDrawing repository, List<(bool, int[])> told) =>
        Create(repository, told, out _);

    private static HybridDrawingVM Create(MemoryDrawing repository, List<(bool, int[])> told, out HybridPeersVM peers)
    {
        var coordinator = DispatchProxy.Create<ICoordinatorSession, Stub>();
        ((Stub)(object)coordinator).Call = (name, _) => name switch
        {
            "get_Permissions" => new CoordinatorPermissions([], [], Self),
            "add_HybridSessionScreenDrawn" or "remove_HybridSessionScreenDrawn" => null,
            _ => throw new NotSupportedException(name)
        };
        var session = DispatchProxy.Create<IHybridSession, Stub>();
        ((Stub)(object)session).Call = (name, args) =>
        {
            if (name == "get_CanDrawOnScreens")
                return true;
            Assert.Equal(nameof(IHybridSession.SetScreenDrawingAsync), name);
            told.Add(((bool)args![0]!, ((IReadOnlyCollection<int>)args[1]!).ToArray()));
            return Task.FromResult(RequestResult.Success);
        };

        var context = new HybridSessionContext(Model(), Self, "c");
        // The connection, the sounds and the commands take no part
        peers = new HybridPeersVM(context, coordinator, null!, null!, new HybridSessionBus(), null, null!, null!);
        return new HybridDrawingVM(context, coordinator, session, null!, peers, repository, null);
    }

    private sealed class MemoryDrawing : IScreenDrawingRepository
    {
        public bool CanDraw { get; private set; }
        public HashSet<int> Forbidden { get; } = [];

        public Task<bool> CanViewersDrawAsync() => Task.FromResult(CanDraw);

        public Task SetCanViewersDrawAsync(bool canDraw)
        {
            CanDraw = canDraw;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyCollection<int>> GetForbiddenAsync(string coordinatorInstanceId, int accountUserId)
        {
            Assert.Equal(("c", Self), (coordinatorInstanceId, accountUserId));
            return Task.FromResult<IReadOnlyCollection<int>>(Forbidden);
        }

        public Task SetForbiddenAsync(string coordinatorInstanceId, int accountUserId, int userId, bool isForbidden)
        {
            if (isForbidden)
                Forbidden.Add(userId);
            else
                Forbidden.Remove(userId);
            return Task.CompletedTask;
        }
    }
}
