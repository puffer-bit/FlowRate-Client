using Client.Application.Chat;
using Client.Application.Coordinator;
using Client.Application.Ports.Repositories;
using Client.Core.Chat;
using Client.Core.Coordinator;
using Client.Core.Users;
using Xunit;

namespace Client.Application.Tests;

public sealed class ChatReadTrackerTests
{
    private const int ChatId = 7;

    /// <summary>A coordinator session that answers with the states of the server and lets the test send more.</summary>
    private sealed class Server
    {
        public Action<ChatReadState>? Changed;
        public List<ChatReadState> States = [new ChatReadState(ChatId, 10, 3, 1)];
        public readonly List<string> Calls = [];
        public ICoordinatorSession Session { get; }

        public Server() =>
            Session = ChatHistoryWindowTests.Proxy<ICoordinatorSession>((method, args) =>
            {
                switch (method)
                {
                    case "add_ChatReadStateChanged":
                        Changed += (Action<ChatReadState>)args![0]!;
                        return null;
                    case "remove_ChatReadStateChanged":
                        Changed -= (Action<ChatReadState>)args![0]!;
                        return null;
                    case nameof(ICoordinatorSession.GetCurrentUser):
                        return new UserModel { Id = 1, CoordinatorInstanceId = "server", Username = "me" };
                    case nameof(ICoordinatorSession.RequestChatReadStates):
                        Calls.Add("states");
                        return Task.FromResult(new RequestResult<IReadOnlyList<ChatReadState>>(States));
                    case nameof(ICoordinatorSession.MarkChatRead):
                        Calls.Add($"mark {args![0]} {args[1]}");
                        return Task.FromResult(new RequestResult<ChatReadState>(
                            new ChatReadState((int)args[0]!, (int)args[1]!, 0, 0)));
                }
                throw new InvalidOperationException(method);
            });
    }

    private sealed class LegacyReads : IChatReadStateRepository
    {
        public readonly List<ChatReadState> Positions = [];
        public bool Deleted;

        public Task<IReadOnlyList<ChatReadState>> GetAsync(string coordinatorInstanceId, int userId) =>
            Task.FromResult<IReadOnlyList<ChatReadState>>(Positions.ToList());

        public Task SetAsync(string coordinatorInstanceId, int userId, ChatReadState state) =>
            throw new InvalidOperationException("Nothing new is written");

        public Task DeleteAsync(string coordinatorInstanceId, int userId)
        {
            Deleted = true;
            Positions.Clear();
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Attach_TakesTheCountsOfTheServer()
    {
        var server = new Server();
        var tracker = new ChatReadTracker();
        var changes = new List<ChatReadState>();
        tracker.StateChanged += changes.Add;

        await tracker.AttachAsync(server.Session);

        Assert.Equal(new ChatReadState(ChatId, 10, 3, 1), tracker.Get(ChatId));
        Assert.Equal([new ChatReadState(ChatId, 10, 3, 1)], changes);
    }

    [Fact]
    public async Task LiveStates_ReplaceTheCounts_DeletedMessagesLowerThem()
    {
        var server = new Server();
        var tracker = new ChatReadTracker();
        await tracker.AttachAsync(server.Session);

        server.Changed!(new ChatReadState(ChatId, 10, 2, 0));

        Assert.Equal(new ChatReadState(ChatId, 10, 2, 0), tracker.Get(ChatId));
    }

    [Fact]
    public async Task MarkRead_ClearsAtOnce_AndOlderStatesOfTheServerAreDropped()
    {
        var server = new Server();
        var tracker = new ChatReadTracker();
        await tracker.AttachAsync(server.Session);

        tracker.MarkRead(ChatId, 15);
        server.Changed!(new ChatReadState(ChatId, 10, 5, 0));
        Assert.Equal(new ChatReadState(ChatId, 15, 0, 0), tracker.Get(ChatId));

        server.Changed!(new ChatReadState(ChatId, 15, 1, 0));
        Assert.Equal(new ChatReadState(ChatId, 15, 1, 0), tracker.Get(ChatId));
    }

    [Fact]
    public async Task MarkRead_Repeated_RaisesNothing()
    {
        var server = new Server();
        var tracker = new ChatReadTracker();
        await tracker.AttachAsync(server.Session);
        tracker.MarkRead(ChatId, 15);
        var raised = 0;
        tracker.StateChanged += _ => raised++;

        tracker.MarkRead(ChatId, 15);
        tracker.MarkRead(ChatId, 12);

        Assert.Equal(0, raised);
    }

    [Fact]
    public async Task Detach_ForgetsTheCounts_AndStopsListening()
    {
        var server = new Server();
        var tracker = new ChatReadTracker();
        await tracker.AttachAsync(server.Session);

        tracker.Detach();

        Assert.Null(tracker.Get(ChatId));
        Assert.Null(server.Changed);
    }

    [Fact]
    public async Task LocalPositions_AreHandedOverBeforeTheStates_AndDeleted()
    {
        var server = new Server();
        var legacy = new LegacyReads { Positions = { new ChatReadState(ChatId, 8, 0, 0), new ChatReadState(9, 0, 0, 0) } };
        var tracker = new ChatReadTracker(legacy);

        await tracker.AttachAsync(server.Session);

        Assert.Equal([$"mark {ChatId} 8", "states"], server.Calls);
        Assert.True(legacy.Deleted);
    }
}
