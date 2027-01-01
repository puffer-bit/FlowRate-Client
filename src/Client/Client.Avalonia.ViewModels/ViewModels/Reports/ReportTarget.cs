using Client.Core.Users;
using Client.ViewModels.Sessions.Chat;
using Client.ViewModels.Sessions.Forward;

namespace Client.ViewModels.Reports;

/// <summary>What is reported: a message, or its author when there is none.</summary>
/// <param name="Summary">The text of the message on one line, or what it is without one.</param>
public sealed record ReportTarget(int UserId, string Name, string? AvatarUrl, int? ChatId = null, int? MessageId = null,
    string? Summary = null)
{
    public static ReportTarget From(UserModel user) => new(user.Id, user.Username, user.AvatarUrl);

    // The report is about who sent the message, whoever wrote it first
    public static ReportTarget From(ChatMessageVM message) => new(message.Message.SenderUserId,
        message.SenderName ?? string.Empty, message.SenderAvatarUrl, message.Message.ChatId, message.Message.Id,
        ForwardSource.SummaryOf(message));
}
