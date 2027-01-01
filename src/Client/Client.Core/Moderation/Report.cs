using Client.Core.Users;
using Shared.Enums;

namespace Client.Core.Moderation;

/// <summary>
/// Everything reported about one message, or about one user, until a moderator closes it. What is reported after that
/// is a new report.
/// </summary>
/// <param name="Target">The reported user, the author of the message; null when they are deleted.</param>
/// <param name="Message">Null when the user is reported.</param>
/// <param name="Complaints">One for each user who reported, the oldest first.</param>
/// <param name="ClosedAt">Null while the report is open.</param>
/// <param name="ClosedBy">Null while the report is open, and when who closed it is deleted.</param>
public sealed record Report(int Id, int TargetUserId, UserModel? Target, ReportedMessage? Message,
    IReadOnlyList<ReportComplaint> Complaints, DateTimeOffset CreatedAt, DateTimeOffset? ClosedAt, UserModel? ClosedBy)
{
    public bool IsOpen => ClosedAt == null;
}

/// <summary>A message as it was when it was first reported, kept whatever happens to it later.</summary>
/// <param name="ChatName">Null for a direct chat.</param>
/// <param name="IsDeleted">The message is no longer in the chat.</param>
public sealed record ReportedMessage(int ChatId, int MessageId, ChatKind ChatKind, string? ChatName, string? Text,
    DateTimeOffset SentAt, bool IsDeleted, IReadOnlyList<ReportedFile> Files);

/// <param name="PreviewId">The reduced image, or the frame of a video; null for other files, which are not kept.</param>
public sealed record ReportedFile(string FileName, string MimeType, long Size, string? PreviewId);

/// <param name="User">Who reported; null when they are deleted.</param>
public sealed record ReportComplaint(int UserId, UserModel? User, ReportReason Reason, string? Comment,
    DateTimeOffset CreatedAt);
