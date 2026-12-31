using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Core.Chat;
using Client.ViewModels.People;
using ReactiveUI;
using Shared.Enums;

namespace Client.ViewModels.Sessions.Chat;

/// <summary>
/// Users blocked by the current one: a channel or a group folds their messages, a direct chat stays to be read
/// but takes nothing new.
/// </summary>
public sealed partial class ActiveChatSessionVM
{
    /// <summary>Contacts and blocking for the menus of the chat.</summary>
    public RelationActions Relations { get; }

    /// <summary>The other member of this direct chat, or null for the other chats.</summary>
    private int? PeerId => _model.Kind == ChatKind.Direct
        ? _model.MemberIds.Where(id => id != _currentUserId).Select(id => (int?)id).FirstOrDefault()
        : null;

    /// <summary>This is a direct chat with a blocked user: a bar with "unblock" stands in place of the input.</summary>
    public bool IsPeerBlocked => PeerId is { } peerId && _coordinatorSession.IsBlocked(peerId);

    public async Task UnblockPeer()
    {
        if (PeerId is not { } peerId)
            return;
        await Relations.Unblock(peerId);
    }

    // What a system message says is about the chat and not from its subject
    private bool IsHidden(ChatMessageModel message) =>
        _model.Kind != ChatKind.Direct && !message.IsSystem && !message.IsMine
        && _coordinatorSession.IsBlocked(message.SenderUserId);

    private void ApplyBlocked(ChatMessageVM message)
    {
        message.IsFromBlocked = IsHidden(message.Message);
        if (message.Reply is { } reply)
            reply.IsSenderBlocked = _model.Kind != ChatKind.Direct && reply.SenderUserId is { } senderId
                && _coordinatorSession.IsBlocked(senderId);
    }

    // Raised on any thread
    private void OnUserRelationsChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_isDisposed)
            return;
        foreach (var message in _messageVms.Values.Concat(_outgoingVms.Values))
        {
            ApplyBlocked(message);
            message.RefreshRelation();
            if (message.IsFromBlocked)
                RemoveUnreadBelow(message.Message.Id);
        }
        _timeline.Refold();
        PublishPins();
        this.RaisePropertyChanged(nameof(IsPeerBlocked));
        StatusBar.IsPeerBlocked = IsPeerBlocked;
        ApplyAccess(_coordinatorSession.Permissions);
    });
}
