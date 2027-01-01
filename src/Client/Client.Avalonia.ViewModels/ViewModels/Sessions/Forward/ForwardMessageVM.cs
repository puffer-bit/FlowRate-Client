using System;
using System.Threading.Tasks;
using Client.Application.Coordinator;
using Client.Core.Chat;
using Shared.Enums;

namespace Client.ViewModels.Sessions.Forward;

/// <summary>The window that forwards a message; the comment goes before it as a message of the user's own.</summary>
public sealed class ForwardMessageVM(ICoordinatorSession session, ForwardSource source, ForwardTargets targets)
    : ChatTargetsVM(session, targets)
{
    public ForwardSource Source { get; } = source;
    public override string QuoteTitle => Source.Author;
    public override string? QuoteText => Source.Summary;
    protected override string SendKey => "forward.send";
    protected override string FailedKey => "forward.failed";

    protected override async Task<ErrorCode?> SendToAsync(ForwardTargetVM target)
    {
        if (await EnsureChatAsync(target) is { } error)
            return error;

        var chatId = target.ChatId!.Value;
        if (Comment.Trim() is { Length: > 0 } comment && !target.IsCommentSent)
        {
            var message = new NewChatMessage
            {
                ChatId = chatId,
                SenderUserId = Session.GetCurrentUser().Id,
                SentTime = DateTimeOffset.UtcNow,
                TextContent = new ChatTextContent { Text = comment },
                ClientMessageId = target.CommentMessageId
            };
            var commented = await RetryAsync(() => Session.SendChatMessage(message, isQuiet: true), result => result.Error);
            if (commented.Error is { } refusal)
                return refusal;
            target.IsCommentSent = true;
        }

        return (await RetryAsync(() => Session.ForwardChatMessage(chatId, Source.Message.ChatId, Source.Message.Id,
            target.ForwardedMessageId), result => result.Error)).Error;
    }
}
