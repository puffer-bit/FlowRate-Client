using Shared.Models.DataTransferObjects.ChatSession.Messages;

namespace Client.Core.Chat;

public sealed class ChatMessageModel
{
    public required int Id { get; init; }
    public required int ChatId { get; init; }

    /// <summary>
    /// The revision of the chat at which this message was last changed.
    /// </summary>
    public long Revision { get; init; }

    public required int SenderUserId { get; init; }

    /// <summary>What the author's client gave the message when sending it; null from older clients and servers.</summary>
    public Guid? ClientMessageId { get; init; }

    /// <summary>Who wrote a forwarded message first; the sender is who forwarded it. Null for a message of one's own.</summary>
    public int? ForwardedFromUserId { get; init; }
    public bool IsForwarded => ForwardedFromUserId.HasValue;
    public required DateTimeOffset SentTime { get; init; }
    public DateTimeOffset? DelayedSentTime { get; init; }
    public DateTimeOffset? DisposeTime { get; init; }
    public DateTimeOffset? EditTime { get; init; }
    public DateTimeOffset? PinnedAt { get; init; }
    public int? PinnedByUserId { get; init; }
    public bool IsPinned => PinnedAt.HasValue;

    public ChatTextContent? TextContent { get; init; }
    public ChatReplyContent? ReplyContent { get; init; }

    public required List<ChatImageContent> Images { get; init; }
    public required List<ChatFileContent> Files { get; init; }

    /// <summary>The preview of the first link of the text, once the server has fetched its page.</summary>
    public ChatLinkPreview? LinkPreview { get; init; }

    /// <summary>The author sent the message without a preview of its link.</summary>
    public bool IsLinkPreviewDisabled { get; init; }

    public required List<ChatReaction> Reactions { get; init; }

    /// <summary>
    /// Who the text mentions, read by the server from its mention tokens.
    /// </summary>
    public List<int> MentionedUserIds { get; init; } = [];
    public bool MentionsEveryone { get; init; }
    public bool MentionsHere { get; init; }

    public bool IsDelayed { get; init; }
    public bool IsEdited { get; init; }
    public bool IsDeleted { get; init; }
    public bool IsReadOnly { get; init; }
    public bool IsSystem { get; init; }
    public ChatSystemContent? SystemContent { get; init; }
    public bool IsDisposable { get; init; }
    public bool IsMine { get; set; }

    /// <summary>
    /// Whether the message calls the given user: by name, or everyone in the chat. A mention of
    /// those online counts too, since whoever sees the message as it comes is online.
    /// </summary>
    public bool Mentions(int userId) =>
        MentionsEveryone || MentionsHere || MentionedUserIds.Contains(userId);

    /// <summary>
    /// Whether the user blocked who the message is from: its sender, except in a direct chat, which stays to be
    /// read, or the first author of a forwarded one. What a system message says is about the chat.
    /// </summary>
    public bool IsFromBlocked(Func<int, bool> isBlocked, bool isDirectChat) =>
        !IsSystem && !IsMine && ((!isDirectChat && isBlocked(SenderUserId))
                                 || (ForwardedFromUserId is { } authorId && isBlocked(authorId)));
}
