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
            SetReaction = (emoji, added) =>
            {
                sent.Add((emoji, added));
                return Task.FromResult(true);
            }
        };
        Assert.True(vm.CanReact);
        var reaction = Assert.Single(vm.Reactions);
        Assert.Equal(1, reaction.Count);
        Assert.False(reaction.IsMine);
        reaction.Toggle();
        Assert.Equal(("👍", true), Assert.Single(sent));
        Assert.False(Assert.Single(vm.Reactions).IsMine);

        vm.Message = Message(new ChatReaction { Emoji = "👍", UserId = 2 }, new ChatReaction { Emoji = "👍", UserId = 1 });
        reaction = Assert.Single(vm.Reactions);
        Assert.Equal(2, reaction.Count);
        Assert.True(reaction.IsMine);
        Assert.True(vm.ReactionChoices.Single(r => r.Emoji == "👍").IsMine);
        reaction.Toggle();
        Assert.Equal(("👍", false), sent.Last());

        composer.IsConnected = false;
        reaction.Toggle();
        Assert.False(vm.CanReact);
        Assert.Equal(2, sent.Count);
        composer.IsConnected = true;
        composer.CanWrite = false;
        reaction.Toggle();
        Assert.Equal(2, sent.Count);
        composer.CanWrite = true;
        vm.IsReactionAllowed = false;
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
            SetReaction = (_, _) => Task.FromResult(false)
        };
        vm.ReactionChoices[0].Toggle();
        Assert.True(vm.HasReactionError);
        Assert.False(string.IsNullOrWhiteSpace(vm.ReactionError));
        Assert.Empty(vm.Reactions);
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
        Assert.DoesNotContain(nameof(ChatMessageVM.ReactionDetails), raised);
        Assert.DoesNotContain(nameof(ChatMessageVM.ReactionChoices), raised);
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
        ((System.Collections.Specialized.INotifyCollectionChanged)vm.Reactions).CollectionChanged += (_, _) => collectionChanges++;

        var details = vm.ReactionDetails;
        Assert.Equal(2, vm.Reactions.Count);
        Assert.Equal(2, vm.Reactions.Count);
        Assert.Same(details, vm.ReactionDetails);

        Assert.Empty(raised);
        Assert.Equal(0, collectionChanges);
    });

    [Fact]
    public Task OnlyAChangeOfAReactingUserRebuildsTheReactions() => TestUiThread.RunAsync(() =>
    {
        var vm = View(Message(new ChatReaction { Emoji = "👍", UserId = 2 }));
        var names = new Dictionary<int, string> { [2] = "anna", [3] = "boris" };
        vm.ApplyUserNames(id => names[id]);
        Assert.Contains("anna", vm.Reactions[0].Details);
        var raised = RaisedBy(vm);

        names[3] = "boris2";
        vm.ApplyUserNames(id => names[id], changedUserIds: [3]);
        Assert.Empty(raised);

        names[2] = "anna2";
        vm.ApplyUserNames(id => names[id], changedUserIds: [2]);
        Assert.Contains("anna2", vm.Reactions[0].Details);
        Assert.Contains("anna2", Assert.Single(vm.ReactionDetails).Name);
        Assert.Contains(nameof(ChatMessageVM.ReactionDetails), raised);
    });
}
