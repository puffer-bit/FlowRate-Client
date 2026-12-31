using System.Collections.Specialized;
using Client.Core.Chat;
using Client.ViewModels.Sessions.Chat;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;
using Xunit;

namespace Client.Application.Tests;

public sealed class ChatTimelineTests : IDisposable
{
    private static readonly DateTimeOffset Start = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Local);
    private readonly ReactiveCommand<ChatMessageModel, RxVoid> _messageCommand =
        ReactiveCommand.Create<ChatMessageModel>(_ => { });
    private readonly ReactiveCommand<int, RxVoid> _userCommand = ReactiveCommand.Create<int>(_ => { });

    // Whatever offset a time carries, the separators follow local dates
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ServerMessagesUseLocalDatesAcrossMidnight(bool utc)
    {
        var timeline = new ChatTimeline();
        DateTimeOffset midnight = new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Local);
        DateTimeOffset At(int minutes) => utc ? midnight.AddMinutes(minutes).ToUniversalTime() : midnight.AddMinutes(minutes);
        var first = Message(1, At(-1));
        var second = Message(2, At(1));

        timeline.AddRange([second, first]);

        Assert.Equal(first.Message.SentTime.ToLocalTime(), first.LocalSentTime);
        Assert.Equal(second.Message.SentTime.ToLocalTime(), second.LocalSentTime);
        Assert.Collection(timeline.Items,
            item => Assert.IsType<ChatDateSeparatorVM>(item),
            item => Assert.Same(first, item),
            item => Assert.IsType<ChatDateSeparatorVM>(item),
            item => Assert.Same(second, item));

        timeline.Remove(first);
        Assert.Equal(2, timeline.Items.Count);
        Assert.Same(second, timeline.Items[1]);
    }
    [Fact]
    public void AppendKeepsRowsAndUpdatesTheLastChain()
    {
        var timeline = new ChatTimeline();
        var first = Message(1, Start);
        var second = Message(2, Start.AddMinutes(1));
        timeline.AddRange([first]);
        var separator = timeline.Items[0];
        var changes = Observe(timeline);

        timeline.AddRange([second]);

        Assert.Same(separator, timeline.Items[0]);
        Assert.Same(first, timeline.Items[1]);
        AssertTimeline(timeline, [first, second]);
        var change = Assert.Single(changes);
        Assert.Equal(NotifyCollectionChangedAction.Add, change.Action);
        Assert.Equal(2, change.NewStartingIndex);
        Assert.Same(second, Assert.Single(change.NewItems!.Cast<object>()));
    }

    [Fact]
    public void OlderPageIsInsertedAsARangeAfterTheExistingSeparator()
    {
        var timeline = new ChatTimeline();
        var newest = Message(3, Start.AddMinutes(2));
        var first = Message(1, Start);
        var second = Message(2, Start.AddMinutes(1));
        timeline.AddRange([newest]);
        var separator = timeline.Items[0];
        var changes = Observe(timeline);

        timeline.AddRange([second, first]);

        AssertTimeline(timeline, [first, second, newest]);
        Assert.Same(separator, timeline.Items[0]);
        var change = Assert.Single(changes);
        Assert.Equal(NotifyCollectionChangedAction.Add, change.Action);
        Assert.Equal(1, change.NewStartingIndex);
        Assert.Equal(new[] { first, second }, change.NewItems!.Cast<ChatMessageVM>());
    }

    [Fact]
    public void InterleavedBatchAcrossDatesKeepsExistingSeparators()
    {
        var timeline = new ChatTimeline();
        var middle = Message(4, Start.AddDays(1).AddMinutes(1));
        var last = Message(7, Start.AddDays(3));
        timeline.AddRange([middle, last]);
        var middleSeparator = timeline.Items[0];
        var lastSeparator = timeline.Items[2];
        var additions = new[]
        {
            Message(1, Start.AddDays(-1)), Message(2, Start),
            Message(3, Start.AddDays(1)), Message(5, Start.AddDays(1).AddMinutes(2)),
            Message(6, Start.AddDays(2)), Message(8, Start.AddDays(4))
        };

        timeline.AddRange(additions.Reverse().ToArray());

        AssertTimeline(timeline, additions.Concat([middle, last]));
        Assert.Same(middleSeparator, timeline.Items[4]);
        Assert.Same(lastSeparator, timeline.Items[10]);
    }

    [Fact]
    public void SameTimestampUsesMessageIdAndRemovalJoinsNeighboringChains()
    {
        var timeline = new ChatTimeline();
        var first = Message(1, Start);
        var middle = Message(2, Start, sender: 2);
        var last = Message(3, Start);
        timeline.AddRange([last, first]);
        timeline.AddRange([middle]);
        AssertTimeline(timeline, [first, middle, last]);
        Assert.True(first.IsSequenceEnd);
        Assert.True(last.IsSequenceStart);

        timeline.Remove(middle);

        AssertTimeline(timeline, [first, last]);
        Assert.False(first.IsSequenceEnd);
        Assert.False(last.IsSequenceStart);
    }

    [Fact]
    public void RemovingLastMessageOnADateRemovesOnlyItsSeparator()
    {
        var timeline = new ChatTimeline();
        var messages = new[] { Message(1, Start), Message(2, Start.AddDays(1)), Message(3, Start.AddDays(2)) };
        timeline.AddRange(messages);
        var firstSeparator = timeline.Items[0];
        var lastSeparator = timeline.Items[4];

        timeline.Remove(messages[1]);
        AssertTimeline(timeline, [messages[0], messages[2]]);
        Assert.Same(firstSeparator, timeline.Items[0]);
        Assert.Same(lastSeparator, timeline.Items[2]);

        timeline.Remove(messages[0]);
        AssertTimeline(timeline, [messages[2]]);
        timeline.Remove(messages[2]);
        Assert.Empty(timeline.Items);
        timeline.Remove(messages[2]);
        Assert.Empty(timeline.Items);
    }

    [Fact]
    public void ChainGapIncludesTwoMinutesAndPreservesGroupingAcrossMidnight()
    {
        var timeline = new ChatTimeline();
        var first = Message(1, Start.Date.AddHours(23).AddMinutes(59));
        var second = Message(2, first.Message.SentTime.AddMinutes(2));
        var third = Message(3, second.Message.SentTime.AddMinutes(2).AddTicks(1));
        timeline.AddRange([third, second, first]);

        AssertTimeline(timeline, [first, second, third]);
        Assert.False(first.IsSequenceEnd);
        Assert.False(second.IsSequenceStart);
        Assert.True(second.IsSequenceEnd);
        Assert.True(third.IsSequenceStart);
    }

    [Fact]
    public void ClearAllowsLoadingTheSameHistoryAgain()
    {
        var timeline = new ChatTimeline();
        var first = Message(1, Start);
        timeline.AddRange([first]);
        timeline.Clear();
        Assert.Empty(timeline.Items);

        timeline.AddRange([first]);
        AssertTimeline(timeline, [first]);
    }

    [Fact]
    public void MixedHistoryPagesAndDeletionsMatchAFullRebuild()
    {
        var timeline = new ChatTimeline();
        var loaded = new List<ChatMessageVM>();
        var random = new Random(42);
        var nextId = 1;
        for (var operation = 0; operation < 300; operation++)
        {
            if (loaded.Count > 0 && random.Next(3) == 0)
            {
                var index = random.Next(loaded.Count);
                timeline.Remove(loaded[index]);
                loaded.RemoveAt(index);
            }
            else
            {
                var batch = Enumerable.Range(0, random.Next(1, 12))
                    .Select(_ => Message(nextId++, Start.AddMinutes(random.Next(-3000, 3000)), random.Next(1, 4)))
                    .ToArray();
                timeline.AddRange(batch);
                loaded.AddRange(batch);
            }

            AssertTimeline(timeline, loaded);
        }
    }

    [Fact]
    public void Replace_KeepsTheRow_WhenTheStoredMessageFitsThere()
    {
        var timeline = new ChatTimeline();
        var first = Message(1, Start);
        var outgoing = Message(-1, Start.AddMinutes(1));
        timeline.AddRange([first, outgoing]);
        var changes = Observe(timeline);

        var stored = Message(2, Start.AddMinutes(1).AddSeconds(1));
        timeline.Replace(outgoing, stored);

        AssertTimeline(timeline, [first, stored]);
        var change = Assert.Single(changes);
        Assert.Equal(NotifyCollectionChangedAction.Replace, change.Action);
        Assert.Equal(2, change.NewStartingIndex);
    }

    [Fact]
    public void Replace_MovesTheMessage_WhenTheServerTimePutsItElsewhere()
    {
        var timeline = new ChatTimeline();
        var first = Message(1, Start);
        var other = Message(2, Start.AddMinutes(2), sender: 2);
        var outgoing = Message(-1, Start.AddMinutes(3));
        timeline.AddRange([first, other, outgoing]);

        // The clock of the device was ahead: the server put the message before the other one
        var stored = Message(3, Start.AddMinutes(1));
        timeline.Replace(outgoing, stored);

        AssertTimeline(timeline, [first, stored, other]);
        Assert.DoesNotContain(outgoing, timeline.Items);
    }

    [Fact]
    public void MessagesOfBlockedUsers_AreFoldedIntoALine_AndOpenedTogether()
    {
        var timeline = new ChatTimeline();
        var first = Message(1, Start);
        var hidden = new[] { Blocked(2, Start.AddMinutes(1)), Blocked(3, Start.AddMinutes(2), sender: 3) };
        var last = Message(4, Start.AddMinutes(3));
        timeline.AddRange([first, .. hidden, last]);

        Assert.Equal(4, timeline.Items.Count);
        Assert.Same(first, timeline.Items[1]);
        var run = Assert.IsType<ChatBlockedRunVM>(timeline.Items[2]);
        Assert.Equal(2, run.Count);
        Assert.Same(last, timeline.Items[3]);

        run.Toggle();
        Assert.Equal(new object[] { first, run, hidden[0], hidden[1], last }, timeline.Items.Skip(1));
        Assert.Equal([false, true], hidden.Select(message => message.IsBlockedRunEnd));

        run.Toggle();
        Assert.Equal(new object[] { first, run, last }, timeline.Items.Skip(1));
    }

    [Fact]
    public void ANewMessageOfABlockedUser_JoinsTheLine_AndAnotherDayStartsItsOwn()
    {
        var timeline = new ChatTimeline();
        timeline.AddRange([Message(1, Start), Blocked(2, Start.AddMinutes(1))]);
        var run = Assert.IsType<ChatBlockedRunVM>(timeline.Items[2]);

        timeline.AddRange([Blocked(3, Start.AddMinutes(2))]);
        Assert.Same(run, timeline.Items[^1]);
        Assert.Equal(2, run.Count);

        timeline.AddRange([Blocked(4, Start.AddDays(1))]);
        Assert.IsType<ChatDateSeparatorVM>(timeline.Items[^2]);
        Assert.NotSame(run, Assert.IsType<ChatBlockedRunVM>(timeline.Items[^1]));
        Assert.Equal(2, run.Count);
    }

    [Fact]
    public void Unblocking_BringsTheMessagesBack()
    {
        var timeline = new ChatTimeline();
        var first = Message(1, Start);
        var second = Blocked(2, Start.AddMinutes(1));
        timeline.AddRange([first, second]);

        second.IsFromBlocked = false;
        timeline.Refold();

        AssertTimeline(timeline, [first, second]);
    }

    [Fact]
    public void RemovingTheLastHiddenMessage_RemovesTheLine_AndRevealOpensIt()
    {
        var timeline = new ChatTimeline();
        var first = Message(1, Start);
        var second = Blocked(2, Start.AddMinutes(1));
        timeline.AddRange([first, second]);

        timeline.Reveal(second);
        Assert.Contains(second, timeline.Items);

        timeline.Remove(second);
        AssertTimeline(timeline, [first]);
    }

    private ChatMessageVM Blocked(int id, DateTimeOffset time, int sender = 2)
    {
        var message = Message(id, time, sender);
        message.IsFromBlocked = true;
        return message;
    }

    private static List<NotifyCollectionChangedEventArgs> Observe(ChatTimeline timeline)
    {
        var changes = new List<NotifyCollectionChangedEventArgs>();
        timeline.Items.CollectionChanged += (_, e) => changes.Add(e);
        return changes;
    }

    private static void AssertTimeline(ChatTimeline timeline, IEnumerable<ChatMessageVM> messages)
    {
        var sorted = messages.OrderBy(vm => vm.Message.SentTime).ThenBy(vm => vm.Message.Id).ToArray();
        var row = 0;
        for (var i = 0; i < sorted.Length; i++)
        {
            if (i == 0 || sorted[i - 1].Message.SentTime.Date != sorted[i].Message.SentTime.Date)
                Assert.IsType<ChatDateSeparatorVM>(timeline.Items[row++]);

            Assert.Same(sorted[i], timeline.Items[row++]);
            Assert.Equal(i == 0 || !Chained(sorted[i - 1], sorted[i]), sorted[i].IsSequenceStart);
            Assert.Equal(i == sorted.Length - 1 || !Chained(sorted[i], sorted[i + 1]), sorted[i].IsSequenceEnd);
        }

        Assert.Equal(row, timeline.Items.Count);
    }

    private static bool Chained(ChatMessageVM earlier, ChatMessageVM later) =>
        earlier.Message.SenderUserId == later.Message.SenderUserId &&
        later.Message.SentTime - earlier.Message.SentTime <= TimeSpan.FromMinutes(2);

    private ChatMessageVM Message(int id, DateTimeOffset time, int sender = 1) => new(new ChatMessageModel
    {
        Id = id, ChatId = 1, SenderUserId = sender, SentTime = time,
        Images = [], Files = [], Reactions = []
    }, 1, _messageCommand, _userCommand, _messageCommand, _messageCommand, _userCommand,
        _ => Task.FromResult(true));

    public void Dispose()
    {
        _messageCommand.Dispose();
        _userCommand.Dispose();
    }
}
