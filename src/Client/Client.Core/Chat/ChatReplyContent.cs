namespace Client.Core.Chat;

public sealed class ChatReplyContent
{
    public required int MessageId { get; init; }
    public int ChatId { get; init; }
    public int? SenderUserId { get; init; }
    public DateTimeOffset SentTime { get; init; }
    public ChatTextContent? TextContent { get; init; }
    public bool HasAttachments { get; init; }
    public bool IsDeleted { get; init; }
}