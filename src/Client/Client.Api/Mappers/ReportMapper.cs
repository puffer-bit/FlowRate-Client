using Client.Core.Moderation;
using Shared.Models.DataTransferObjects;
using Shared.Models.Media;

namespace Client.Api.Mappers;

internal static class ReportMapper
{
    private const string PreviewPrefix = MediaEndpoints.Reports + "/";

    public static Report ToModel(this ReportDTO dto) => new(dto.Id, dto.TargetUserId, dto.Target?.ToModel(),
        dto.Message?.ToModel(), dto.Complaints.Select(ToModel).ToList(), dto.CreatedAt, dto.ClosedAt,
        dto.ClosedBy?.ToModel());

    private static ReportedMessage ToModel(this ReportedMessageDTO dto) => new(dto.ChatId, dto.MessageId, dto.ChatKind,
        dto.ChatName, dto.Text, dto.SentAt, dto.IsDeleted,
        dto.Files.Select(file => new ReportedFile(file.FileName, file.MimeType, file.Size, PreviewIdOf(file))).ToList());

    private static ReportComplaint ToModel(ReportComplaintDTO dto) =>
        new(dto.UserId, dto.User?.ToModel(), dto.Reason, dto.Comment, dto.CreatedAt);

    private static string? PreviewIdOf(ReportedFileDTO file) =>
        file.PreviewUrl?.StartsWith(PreviewPrefix, StringComparison.Ordinal) == true
            ? file.PreviewUrl[PreviewPrefix.Length..]
            : null;
}
