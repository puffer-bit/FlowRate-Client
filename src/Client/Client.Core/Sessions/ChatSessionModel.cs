namespace Client.Core.Sessions;

public sealed class ChatSessionModel : SessionModel
{
    public Shared.Enums.ChatKind Kind { get; init; }
    public int[] MemberIds { get; init; } = [];
    public Client.Core.Chat.ChatMessageModel? LastMessage { get; init; }
    public bool IsPrivate => Kind != Shared.Enums.ChatKind.ServerChannel;

    public required int CreatorUserId { get; init; }
    public int? OwnerUserId { get; init; }
    public string? Description { get; init; }
    /// <summary>The picture of a group; null shows the first letter of its name.</summary>
    public string? AvatarUrl { get; init; }

    public bool IsReadOnly { get; init; }
    public bool IsArchived { get; init; }
    public bool IsAttachmentsAllowed { get; init; }
    public bool IsVoiceMessagesAllowed { get; init; }
    public bool IsVideoMessagesAllowed { get; init; }
    public bool IsDelayedMessagesAllowed { get; init; }
}