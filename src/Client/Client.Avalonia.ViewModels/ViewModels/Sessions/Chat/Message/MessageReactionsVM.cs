using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Client.Avalonia.Localization;
using Client.Core.Chat;
using Shared.Models.DataTransferObjects.ChatSession.Messages.Reactions;
using ReactiveUI;

namespace Client.ViewModels.Sessions.Chat;

/// <summary>
/// The reactions of one message: the groups under the bubble, the full list with who set them, and putting one.
/// </summary>
/// <param name="message">The message as it is now; the owner tells this part when it changes.</param>
/// <param name="closeMenu">Closes the message menu before a reaction chosen in it goes out.</param>
public sealed class MessageReactionsVM(Func<ChatMessageModel> message, int currentUserId, ChatComposerVM? composer,
    Func<Task> closeMenu) : ReactiveObject
{
    private readonly ObservableCollection<ChatReactionVM> _items = [];

    /// <summary>The reactions grouped by emoji, updated in place so the view keeps the ones that stay.</summary>
    public IReadOnlyList<ChatReactionVM> Items => _items;

    private IReadOnlyList<ChatReactionDetailVM>? _details;

    /// <summary>Every reaction with who set it and when, the earliest first.</summary>
    public IReadOnlyList<ChatReactionDetailVM> Details => _details ??= DetailsOf(message().Reactions);

    /// <summary>The emoji of the picker, each marked with how many put it and whether we did.</summary>
    public IReadOnlyList<ChatReactionVM> Choices
    {
        get
        {
            var reactions = message().Reactions;
            return ChatReactionEmoji.All.Select(emoji => new ChatReactionVM(emoji,
                reactions.Count(r => r.Emoji == emoji),
                reactions.Any(r => r.Emoji == emoji && r.UserId == currentUserId), ReactAsync)).ToList();
        }
    }

    public Func<string, bool, Task<bool>>? SetReaction { get; set; }

    public bool IsAllowed { get; set; } = true;

    public bool CanReact => IsAllowed && SetReaction != null
                            && message() is { IsSystem: false, IsReadOnly: false, IsDeleted: false }
                            && composer is { CanWrite: true, IsConnected: true };

    public string? Error
    {
        get;
        private set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => Error != null;

    private bool _isSetting;

    public Task ChooseAsync(string emoji) => ReactAsync(emoji, true);

    /// <summary>Puts the reaction, or takes it back when it is already ours; no menu is involved.</summary>
    public void Toggle(string emoji) => _ = ReactAsync(emoji, false);

    private async Task ReactAsync(string emoji, bool fromMenu)
    {
        if (fromMenu)
            await closeMenu();
        if (!CanReact || _isSetting)
            return;

        _isSetting = true;
        Error = null;
        try
        {
            var add = !message().Reactions.Any(r => r.UserId == currentUserId && r.Emoji == emoji);
            if (!await SetReaction!(emoji, add))
                Error = Strings.Get("chat.reaction.failed");
        }
        finally
        {
            _isSetting = false;
        }
    }

    /// <summary>The rights of the user or the state of the chat changed.</summary>
    public void RefreshAccess() => this.RaisePropertyChanged(nameof(CanReact));

    /// <summary>The message has other reactions now.</summary>
    public void OnReactionsChanged()
    {
        Refresh();
        this.RaisePropertyChanged(nameof(Choices));
    }

    public void Refresh()
    {
        var groups = message().Reactions.GroupBy(reaction => reaction.Emoji).ToArray();
        var emojis = groups.Select(group => group.Key).ToHashSet();
        for (var index = _items.Count - 1; index >= 0; index--)
            if (!emojis.Contains(_items[index].Emoji))
                _items.RemoveAt(index);
        for (var index = 0; index < groups.Length; index++)
        {
            var group = groups[index];
            var count = group.Select(reaction => reaction.UserId).Distinct().Count();
            var mine = group.Any(reaction => reaction.UserId == currentUserId);
            var details = string.Join("\n", DetailsOf(group).Select(detail => $"{detail.Name} — {detail.TimeText}"));
            var reaction = _items.FirstOrDefault(item => item.Emoji == group.Key);
            if (reaction == null)
                _items.Insert(index, new ChatReactionVM(group.Key, count, mine, ReactAsync, details));
            else
            {
                var previous = _items.IndexOf(reaction);
                if (previous != index)
                    _items.Move(previous, index);
                reaction.Update(count, mine, details);
            }
        }

        _details = null;
        this.RaisePropertyChanged(nameof(Details));
    }

    private List<ChatReactionDetailVM> DetailsOf(IEnumerable<ChatReaction> reactions) => reactions
        .OrderBy(reaction => reaction.ReactedAt ?? DateTimeOffset.MinValue)
        .Select(reaction => new ChatReactionDetailVM(reaction.Emoji,
            _nameOf?.Invoke(reaction.UserId) ?? Strings.Get("chat.unknownUser"),
            ChatReceiptTime.Format(reaction.ReactedAt), reaction.UserId,
            _senders?.FindAvatarUrl(reaction.UserId), _senders?.FindStatus(reaction.UserId),
            _senders?.IsMobile(reaction.UserId) ?? false))
        .ToList();

    private Func<int, string>? _nameOf;
    private ChatSenderDirectory? _senders;

    /// <summary>
    /// Names of the users who reacted, from the chat's directory, which also gives their avatars and statuses;
    /// called again when they change.
    /// </summary>
    /// <param name="changedUserIds">The users that changed; null when any of them may have.</param>
    public void ApplyUserNames(Func<int, string> nameOf, ChatSenderDirectory? senders = null,
        IReadOnlyCollection<int>? changedUserIds = null)
    {
        bool isFirst = _nameOf == null;
        _nameOf = nameOf;
        _senders = senders;
        var reactions = message().Reactions;
        if (reactions.Count == 0)
            return;
        if (isFirst || changedUserIds == null || reactions.Any(reaction => changedUserIds.Contains(reaction.UserId)))
            Refresh();
    }
}
