using Client.Core.Chat;
using Client.ViewModels.Sessions.Chat;
using ReactiveUI;
using Xunit;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.Application.Tests;

public sealed class ChatReactionsTests
{
    private static ChatMessageModel Message(params ChatReaction[] reactions) => new()
    {
        Id = 5, ChatId = 7, SenderUserId = 9, SentTime = DateTimeOffset.UtcNow,
        Images = [], Files = [], Reactions = reactions.ToList()
    };

    [Fact]
    public Task CountsSelectionAndToggleFollowServerUpdates() => TestUiThread.RunAsync(() =>
    {
        using var messages = ReactiveCommand.Create<ChatMessageModel>(_ => { });
        using var users = ReactiveCommand.Create<int>(_ => { });
        using var composer = new ChatComposerVM(7, "chat", false, ChatComposerTests.CreateSession(), 1, null!, null!, null!,
            _ => Task.CompletedTask) { CanWrite = true, IsConnected = true };
        var sent = new List<(string Emoji, bool Added)>();
        var vm = new ChatMessageVM(Message(new ChatReaction { Emoji = "👍", UserId = 2 }), 1,
            messages, users, messages, messages, users, _ => Task.FromResult(true), composer: composer)
        {
            Reactions =
            {
                SetReaction = (emoji, added) =>
                {
                    sent.Add((emoji, added));
                    return Task.FromResult(true);
                }
            }
        };
        Assert.True(vm.Reactions.CanReact);
        var reaction = Assert.Single(vm.Reactions.Items);
        Assert.Equal(1, reaction.Count);
        Assert.False(reaction.IsMine);
        reaction.Toggle();
        Assert.Equal(("👍", true), Assert.Single(sent));
        Assert.False(Assert.Single(vm.Reactions.Items).IsMine);

        vm.Message = Message(new ChatReaction { Emoji = "👍", UserId = 2 }, new ChatReaction { Emoji = "👍", UserId = 1 });
        reaction = Assert.Single(vm.Reactions.Items);
        Assert.Equal(2, reaction.Count);
        Assert.True(reaction.IsMine);
        Assert.True(vm.Reactions.Choices.Single(r => r.Emoji == "👍").IsMine);
        reaction.Toggle();
        Assert.Equal(("👍", false), sent.Last());

        composer.IsConnected = false;
        reaction.Toggle();
        Assert.False(vm.Reactions.CanReact);
        Assert.Equal(2, sent.Count);
        composer.IsConnected = true;
        composer.CanWrite = false;
        reaction.Toggle();
        Assert.Equal(2, sent.Count);
        composer.CanWrite = true;
        vm.Reactions.IsAllowed = false;
        reaction.Toggle();
        Assert.Equal(2, sent.Count);
    });

    [Fact]
    public Task FailureIsVisibleAndDoesNotChangeTheMessage() => TestUiThread.RunAsync(() =>
    {
        using var messages = ReactiveCommand.Create<ChatMessageModel>(_ => { });
        using var users = ReactiveCommand.Create<int>(_ => { });
        using var composer = new ChatComposerVM(7, "chat", false, ChatComposerTests.CreateSession(), 1, null!, null!, null!,
            _ => Task.CompletedTask) { CanWrite = true, IsConnected = true };
        var vm = new ChatMessageVM(Message(), 1, messages, users, messages, messages, users,
            _ => Task.FromResult(true), composer: composer)
        {
            Reactions = { SetReaction = (_, _) => Task.FromResult(false) }
        };
        vm.Reactions.Choices[0].Toggle();
        Assert.True(vm.Reactions.HasError);
        Assert.False(string.IsNullOrWhiteSpace(vm.Reactions.Error));
        Assert.Empty(vm.Reactions.Items);
    });

    private static ChatMessageVM View(ChatMessageModel message)
    {
        var messages = ReactiveCommand.Create<ChatMessageModel>(_ => { });
        var users = ReactiveCommand.Create<int>(_ => { });
        return new ChatMessageVM(message, 1, messages, users, messages, messages, users, _ => Task.FromResult(true));
    }

    private static List<string?> RaisedBy(ChatMessageVM vm)
    {
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        vm.Reactions.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        return raised;
    }

    [Fact]
    public Task ANewRevisionRaisesOnlyWhatItChanged() => TestUiThread.RunAsync(() =>
    {
        var reaction = new ChatReaction { Emoji = "👍", UserId = 2 };
        var vm = View(Message(reaction));
        var raised = RaisedBy(vm);

        var pinned = Message(new ChatReaction { Emoji = "👍", UserId = 2 });
        vm.Message = new ChatMessageModel
        {
            Id = pinned.Id, ChatId = pinned.ChatId, SenderUserId = pinned.SenderUserId, SentTime = pinned.SentTime,
            Images = [], Files = [], Reactions = pinned.Reactions, Revision = 2, PinnedAt = DateTimeOffset.UtcNow
        };

        Assert.Contains(nameof(ChatMessageVM.IsPinned), raised);
        Assert.Contains(nameof(ChatMessageVM.ShowsUnpinItem), raised);
        Assert.DoesNotContain(nameof(MessageReactionsVM.Details), raised);
        Assert.DoesNotContain(nameof(MessageReactionsVM.Choices), raised);
        Assert.DoesNotContain(nameof(ChatMessageVM.HasText), raised);
        Assert.DoesNotContain(nameof(ChatMessageVM.CanEdit), raised);
        Assert.DoesNotContain(nameof(ChatMessageVM.LinkPreview), raised);
    });

    [Fact]
    public Task ReadingTheReactionsChangesNothing() => TestUiThread.RunAsync(() =>
    {
        var vm = View(Message(new ChatReaction { Emoji = "👍", UserId = 2 }, new ChatReaction { Emoji = "🔥", UserId = 3 }));
        var raised = RaisedBy(vm);
        var collectionChanges = 0;
        ((System.Collections.Specialized.INotifyCollectionChanged)vm.Reactions.Items).CollectionChanged += (_, _) => collectionChanges++;

        var details = vm.Reactions.Details;
        Assert.Equal(2, vm.Reactions.Items.Count);
        Assert.Equal(2, vm.Reactions.Items.Count);
        Assert.Same(details, vm.Reactions.Details);

        Assert.Empty(raised);
        Assert.Equal(0, collectionChanges);
    });

    [Fact]
    public Task OnlyAChangeOfAReactingUserRebuildsTheReactions() => TestUiThread.RunAsync(() =>
    {
        var vm = View(Message(new ChatReaction { Emoji = "👍", UserId = 2 }));
        var names = new Dictionary<int, string> { [2] = "anna", [3] = "boris" };
        vm.Reactions.ApplyUserNames(id => names[id]);
        Assert.Contains("anna", vm.Reactions.Items[0].Details);
        var raised = RaisedBy(vm);

        names[3] = "boris2";
        vm.Reactions.ApplyUserNames(id => names[id], changedUserIds: [3]);
        Assert.Empty(raised);

        names[2] = "anna2";
        vm.Reactions.ApplyUserNames(id => names[id], changedUserIds: [2]);
        Assert.Contains("anna2", vm.Reactions.Items[0].Details);
        Assert.Contains("anna2", Assert.Single(vm.Reactions.Details).Name);
        Assert.Contains(nameof(MessageReactionsVM.Details), raised);
    });
}
