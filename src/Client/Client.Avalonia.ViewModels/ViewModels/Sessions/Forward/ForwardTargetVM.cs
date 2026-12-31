using System;
using Client.Avalonia.Localization;
using Client.Core.Users;
using Client.ViewModels.Profile;
using Client.ViewModels.Sessions.List;
using Client.Core.Sessions;
using ReactiveUI;
using Shared.Enums.User;

namespace Client.ViewModels.Sessions.Forward;

/// <summary>A chat a message can be forwarded to, or a contact there is no chat with yet.</summary>
public sealed class ForwardTargetVM : ReactiveObject
{
    public string Name { get; }
    public string About { get; }
    public string? AvatarUrl { get; }

    /// <summary>The status of the other person of a direct chat; null for the rest.</summary>
    public UserStatus? Status { get; }
    public bool IsMobile { get; }
    public UserKind Kind { get; }
    public bool IsChannel { get; }

    /// <summary>Null for a contact until the chat with them is made.</summary>
    public int? ChatId { get; internal set; }

    /// <summary>The contact to make the chat with.</summary>
    public int? ContactId { get; }

    public bool IsPicked { get; internal set => this.RaiseAndSetIfChanged(ref field, value); }

    /// <summary>False for the others once as many chats are picked as one message can go to.</summary>
    public bool CanPick { get; internal set => this.RaiseAndSetIfChanged(ref field, value); } = true;

    // Kept for every attempt, so that one after a lost answer stores nothing twice
    internal Guid CommentMessageId { get; } = Guid.NewGuid();
    internal Guid ForwardedMessageId { get; } = Guid.NewGuid();
    internal bool IsCommentSent { get; set; }

    public ForwardTargetVM(ChatSessionVM chat)
    {
        ChatId = chat.Model.Id;
        Name = chat.DisplayName;
        AvatarUrl = chat.AvatarUrl;
        IsChannel = !chat.IsPrivate;
        if (chat.IsDirect)
        {
            Status = chat.PeerStatus;
            IsMobile = chat.PeerIsMobile;
            Kind = chat.PeerKind;
        }

        About = IsChannel ? Strings.Get("forward.channel")
            : chat.IsGroup ? Strings.Format("forward.members", ("count", ((ChatSessionModel)chat.Model).MemberIds.Length))
            : Status is { } status ? UserStatusText.Of(status) : string.Empty;
    }

    public ForwardTargetVM(UserModel contact)
    {
        ContactId = contact.Id;
        Name = contact.DisplayName ?? contact.Username;
        AvatarUrl = contact.AvatarUrl;
        Status = contact.Status;
        IsMobile = contact.IsMobile;
        Kind = contact.Kind;
        About = UserStatusText.Of(contact.Status);
    }
}
