using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media;
using Client.Application.Coordinator;
using Client.Avalonia.Localization;
using Client.Core.Chat;
using Client.Core.Moderation;
using Client.Images;
using Client.Services;
using ReactiveUI;
using Shared.Enums;
using Shared.Enums.User;

namespace Client.ViewModels.Reports;

/// <summary>What one user said in their report.</summary>
public sealed record ReportComplaintVM(string Reason, string? Comment, string By)
{
    public bool HasComment => !string.IsNullOrEmpty(Comment);
}

/// <summary>An image kept with a report; it is fetched for the card and not stored on the device.</summary>
public sealed class ReportPictureVM : ReactiveObject
{
    private const int MaxSide = 640;

    public string FileName { get; }
    public IImage? Image { get; private set => this.RaiseAndSetIfChanged(ref field, value); }

    /// <summary>Done once the image is there, or is known not to come.</summary>
    public Task Loaded { get; }

    public ReportPictureVM(ICoordinatorSession session, string fileName, string previewId)
    {
        FileName = fileName;
        Loaded = LoadAsync(session, previewId);
    }

    private async Task LoadAsync(ICoordinatorSession session, string previewId)
    {
        try
        {
            using var content = new MemoryStream();
            if (await session.DownloadReportPreview(previewId, content) != MediaTransferResult.NoError)
                return;
            content.Position = 0;
            Image = await ImageDecoding.RunAsync(() => Pictures.Decode(content, MaxSide));
        }
        catch (Exception)
        {
            // Not an image after all: the card shows the name of the file
        }
    }
}

/// <summary>Everything reported about one message or one person, as a card of the list.</summary>
public sealed class ReportCardVM : ReactiveObject
{
    private readonly ICoordinatorSession _session;
    private readonly Func<int, bool> _hasChannel;

    public int Id => Report.Id;
    public Report Report { get; private set; }

    public string TargetName => Report.Target?.Username ?? Strings.Get("chat.deletedUser");
    public string? TargetAvatarUrl => Report.Target?.AvatarUrl;
    public bool HasTarget => Report.Target != null;

    /// <summary>The chat and the time of the message, or that the person is reported.</summary>
    public string Place => Report.Message is { } message
        ? $"{ChatName(message)} · {ReportTexts.Time(message.SentAt)}"
        : Strings.Get("report.about.user");

    public bool HasMessage => Report.Message != null;
    public string? Text => Report.Message?.Text;
    public bool HasText => !string.IsNullOrWhiteSpace(Text);

    // What the message had never changes, so the images are fetched once
    public IReadOnlyList<ReportPictureVM> Pictures { get; }
    public bool HasPictures => Pictures.Count > 0;

    /// <summary>The files that are not shown as an image; only their names are kept.</summary>
    public string? Files { get; }
    public bool HasFiles => Files != null;

    public IReadOnlyList<ReportComplaintVM> Complaints { get; private set; } = [];

    public bool IsOpen => Report.IsOpen;
    private bool IsMessageDeleted => Report.Message?.IsDeleted == true;
    private bool IsBanned => Report.Target?.State == UserState.Banned;

    // The roles of a deleted user are gone, and so is whoever they would protect
    private bool IsOutranked => Report.Target is not { } target || _session.Permissions.Outranks(target.RoleIds);

    public bool CanDelete => HasMessage && !IsMessageDeleted && IsOutranked;
    public bool CanBan => HasTarget && !IsBanned && IsOutranked && _session.Permissions.Has(Permission.BanMembers);

    /// <summary>A moderator is not let into a private chat: the card has the message.</summary>
    public bool CanGoToMessage => Report.Message is { IsDeleted: false, ChatKind: ChatKind.ServerChannel } message
        && _hasChannel(message.ChatId);

    public bool CanReopen => !IsOpen;
    public bool HasMenu => CanGoToMessage || HasTarget || CanReopen;

    /// <summary>What was done about the report, on one line.</summary>
    public string Done => string.Join(" · ", DoneParts());
    public bool HasDone => Done.Length > 0;

    /// <summary>A change is on its way to the server.</summary>
    public bool IsBusy { get; set => this.RaiseAndSetIfChanged(ref field, value); }

    /// <param name="hasChannel">Whether the current user sees the channel with the given id.</param>
    public ReportCardVM(ICoordinatorSession session, Report report, Func<int, bool> hasChannel)
    {
        _session = session;
        _hasChannel = hasChannel;
        Report = report;
        var files = report.Message?.Files ?? [];
        Pictures = files.Where(file => file.PreviewId != null)
            .Select(file => new ReportPictureVM(session, file.FileName, file.PreviewId!)).ToList();
        Files = files.Any(file => file.PreviewId == null)
            ? string.Join(", ", files.Where(file => file.PreviewId == null).Select(file => file.FileName))
            : null;
        UpdateComplaints();
    }

    public void Update(Report report)
    {
        if (ReferenceEquals(Report, report))
            return;
        var complaints = Report.Complaints;
        Report = report;
        if (!complaints.SequenceEqual(report.Complaints))
            UpdateComplaints();
        RaiseAll();
    }

    /// <summary>The language, the permissions or the channels changed.</summary>
    public void Refresh()
    {
        UpdateComplaints();
        RaiseAll();
    }

    private void UpdateComplaints()
    {
        Complaints = Report.Complaints.Select(complaint => new ReportComplaintVM(ReportTexts.Of(complaint.Reason),
            complaint.Comment,
            $"{complaint.User?.Username ?? Strings.Get("chat.deletedUser")} · {ReportTexts.Time(complaint.CreatedAt)}")).ToList();
        this.RaisePropertyChanged(nameof(Complaints));
    }

    private static string ChatName(ReportedMessage message) => message.ChatKind switch
    {
        ChatKind.ServerChannel => "#" + message.ChatName,
        ChatKind.Group => Strings.Format("report.chat.group", ("name", message.ChatName)),
        _ => Strings.Get("report.chat.direct")
    };

    private IEnumerable<string> DoneParts()
    {
        if (IsMessageDeleted)
            yield return Strings.Get("report.done.deleted");
        if (IsBanned)
            yield return Strings.Get("report.done.banned");
        if (Report.ClosedAt is { } closedAt)
            yield return Report.ClosedBy is { State: not UserState.System } closedBy
                ? Strings.Format("report.done.closedBy", ("name", closedBy.Username), ("time", ReportTexts.Time(closedAt)))
                : Strings.Format("report.done.closed", ("time", ReportTexts.Time(closedAt)));
    }

    private void RaiseAll()
    {
        foreach (var property in ChangingProperties)
            this.RaisePropertyChanged(property);
    }

    private static readonly string[] ChangingProperties =
    [
        nameof(TargetName), nameof(TargetAvatarUrl), nameof(HasTarget), nameof(Place), nameof(IsOpen), nameof(CanDelete),
        nameof(CanBan), nameof(CanGoToMessage), nameof(CanReopen), nameof(HasMenu), nameof(Done), nameof(HasDone)
    ];
}
