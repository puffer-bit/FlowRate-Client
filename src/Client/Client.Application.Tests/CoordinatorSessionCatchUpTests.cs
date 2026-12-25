using Client.Application.Coordinator;
using Client.Application.Tests.Fakes;
using Client.Core.Chat;
using Client.Core.Coordinator;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Client.Application.Tests;

public sealed class CoordinatorSessionCatchUpTests
{
    private const int ChatId = 7;
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(5);

    private static ChatMessageModel Message(int id, long revision, bool isDeleted = false) => new()
    {
        Id = id, ChatId = ChatId, Revision = revision, SenderUserId = 2, SentTime = DateTimeOffset.UtcNow,
        TextContent = isDeleted ? null : new ChatTextContent { Text = $"message {id} at {revision}" },
        IsDeleted = isDeleted, Images = [], Files = [], Reactions = []
    };

    private sealed class Raised
    {
        public List<int> Added { get; } = [];
        public List<int> Edited { get; } = [];
        public List<int> Deleted { get; } = [];
    }

    private static async Task<(CoordinatorSession Session, FakeGateway Gateway, Raised Raised)> ConnectAsync(
        bool catchesUp, params ChatMessageModel[] history)
    {
        var (gateway, fake) = FakeGateway.Create();
        fake.ChatChanges[ChatId] = [..history];
        var session = new CoordinatorSession(gateway, new NoTrustedCertificates(), NullLoggerFactory.Instance)
        {
            CatchesUpMissedMessages = catchesUp
        };

        var raised = new Raised();
        session.TextMessageAdded += (_, message) => { lock (raised) raised.Added.Add(message.Id); };
        session.TextMessageEdited += (_, message) => { lock (raised) raised.Edited.Add(message.Id); };
        session.TextMessageDeleted += (_, messageId, _) => { lock (raised) raised.Deleted.Add(messageId); };

        await session.Connect("server", 1, null, new RegisterLoginPlan());
        Assert.Equal(CoordinatorState.Connected, session.ConnectionStatus);
        await IdleAsync(session);
        return (session, fake, raised);
    }

    private static async Task IdleAsync(CoordinatorSession session)
    {
        var deadline = DateTimeOffset.UtcNow + Soon;
        while (session.IsCatchingUp)
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, "Still catching up");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    private static async Task ReconnectAsync(CoordinatorSession session, FakeGateway gateway)
    {
        gateway.LoseConnection();
        var deadline = DateTimeOffset.UtcNow + Soon;
        while (session.ConnectionStatus == CoordinatorState.Connected)
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, "The loss was not noticed");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        while (session.ConnectionStatus != CoordinatorState.Connected)
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, $"Still {session.ConnectionStatus}");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        await IdleAsync(session);
    }

    [Fact]
    public async Task FirstLogin_RaisesNothing_AndAReconnectRaisesWhatWasMissed()
    {
        var (session, gateway, raised) = await ConnectAsync(true, Message(1, 1), Message(2, 2));
        Assert.Empty(raised.Added);
        Assert.Empty(gateway.ChangeRequests);

        // While away: the second message is edited, a third one sent, the first one deleted
        gateway.ChatChanges[ChatId].AddRange([Message(2, 3), Message(3, 4), Message(1, 5, isDeleted: true)]);
        await ReconnectAsync(session, gateway);

        Assert.Equal(new[] { (ChatId, 2L) }, gateway.ChangeRequests);
        Assert.Equal(new[] { 3 }, raised.Added);
        Assert.Equal(new[] { 2 }, raised.Edited);
        Assert.Equal(new[] { 1 }, raised.Deleted);
        session.Dispose();
    }

    [Fact]
    public async Task WhatCameLive_MovesTheMark_AndIsNotRaisedAgain()
    {
        var (session, gateway, raised) = await ConnectAsync(true, Message(1, 1));

        var live = Message(2, 2);
        gateway.ChatChanges[ChatId].Add(live);
        gateway.Raise(new ChatMessageAddedEvent(ChatId, live));

        gateway.ChatChanges[ChatId].Add(Message(3, 3));
        await ReconnectAsync(session, gateway);

        Assert.Equal(new[] { (ChatId, 2L) }, gateway.ChangeRequests);
        Assert.Equal(new[] { 2, 3 }, raised.Added);
        Assert.Empty(raised.Edited);
        session.Dispose();
    }

    [Fact]
    public async Task WithoutCatchingUp_AReconnectAsksNothing()
    {
        var (session, gateway, raised) = await ConnectAsync(false, Message(1, 1));

        gateway.ChatChanges[ChatId].Add(Message(2, 2));
        await ReconnectAsync(session, gateway);

        Assert.Empty(gateway.ChangeRequests);
        Assert.Empty(raised.Added);
        session.Dispose();
    }
}
