using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Client.Application.Coordinator;
using Client.Avalonia.Localization;
using Client.Core.Coordinator;
using Client.Services;
using ReactiveUI;
using Shared.Enums;
using Shared.Validation;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Reports;

/// <summary>A reason in the form; one is picked at a time.</summary>
public sealed class ReportReasonVM(ReportReason reason) : ReactiveObject
{
    public ReportReason Reason => reason;
    public string Text => ReportTexts.Of(reason);
    public bool IsPicked { get; set => this.RaiseAndSetIfChanged(ref field, value); }
    public void UpdateTexts() => this.RaisePropertyChanged(nameof(Text));
}

/// <summary>The form a user reports a message or a person to the moderators with.</summary>
public sealed class ReportVM : ReactiveObject, IDisposable
{
    private readonly ICoordinatorSession _session;

    public ReportTarget Target { get; }
    private bool IsMessage => Target.MessageId != null;
    public string Title => Strings.Get(IsMessage ? "report.title.message" : "report.title.user");
    public string Summary => Target.Summary ?? Strings.Get("report.user");

    public IReadOnlyList<ReportReasonVM> Reasons { get; } =
        Enum.GetValues<ReportReason>().Select(reason => new ReportReasonVM(reason)).ToList();

    public ReportReasonVM? Picked => Reasons.FirstOrDefault(reason => reason.IsPicked);
    private bool IsOther => Picked?.Reason == ReportReason.Other;

    public string Comment
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value ?? string.Empty);
            this.RaisePropertyChanged(nameof(CanSend));
        }
    } = string.Empty;

    public int CommentMaxLength => Limits.ReportCommentMaxLength;
    public string CommentHint => Strings.Get(IsOther ? "report.comment.other" : "report.comment");

    /// <summary>The server keeps blocked users, and this one is not blocked yet.</summary>
    public bool CanBlock { get; }
    public bool AlsoBlock { get; set => this.RaiseAndSetIfChanged(ref field, value); }

    /// <summary>"Other" says nothing by itself, so it needs the words.</summary>
    public bool CanSend => !IsBusy && Picked != null && (!IsOther || Comment.Trim().Length > 0);

    public bool IsBusy
    {
        get;
        private set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(CanSend));
        }
    }

    public string? Error { get; private set => this.RaiseAndSetIfChanged(ref field, value); }

    /// <summary>The moderators have the report.</summary>
    public bool IsSent { get; private set; }

    /// <summary>How blocking ended, when it was asked for.</summary>
    public RequestResult? BlockResult { get; private set; }

    public ReactiveCommand<RxVoid, RxVoid> SendCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> CloseCommand { get; }
    public Interaction<RxVoid, RxVoid> CloseWindow { get; } = new();

    public ReportVM(ICoordinatorSession session, ReportTarget target)
    {
        _session = session;
        Target = target;
        CanBlock = session.HasUserRelations && !session.IsBlocked(target.UserId);
        Strings.LanguageChanged += UpdateTexts;

        SendCommand = ReactiveCommand.CreateFromTask(SendAsync,
            this.WatchProperty(nameof(CanSend), vm => vm.CanSend));
        CloseCommand = ReactiveCommand.CreateFromTask(CloseAsync,
            this.WatchProperty(nameof(IsBusy), vm => !vm.IsBusy));
    }

    public void Pick(ReportReasonVM picked)
    {
        if (IsBusy)
            return;
        foreach (var reason in Reasons)
            reason.IsPicked = reason == picked;
        Error = null;
        this.RaisePropertyChanged(nameof(CommentHint));
        this.RaisePropertyChanged(nameof(CanSend));
    }

    private async Task SendAsync()
    {
        if (!CanSend)
            return;

        Error = null;
        IsBusy = true;
        try
        {
            var reason = Picked!.Reason;
            var comment = Comment.Trim() is { Length: > 0 } text ? text : null;
            var result = Target is { ChatId: { } chatId, MessageId: { } messageId }
                ? await _session.ReportMessage(chatId, messageId, reason, comment)
                : await _session.ReportUser(Target.UserId, reason, comment);
            if (!result.IsSuccess)
            {
                // A rejection by the server as a whole is told about on its own
                Error = result.IsRejected ? null : Describe(result.Error);
                return;
            }

            IsSent = true;
            if (CanBlock && AlsoBlock)
                BlockResult = await _session.SetBlocked(Target.UserId, true);
        }
        finally
        {
            IsBusy = false;
        }

        await CloseAsync();
    }

    private static string Describe(ErrorCode? error) => Strings.Get(error switch
    {
        ErrorCode.TooManyReports => "report.error.tooMany",
        ErrorCode.MessageNotFound or ErrorCode.ChatNotFound => "report.error.messageGone",
        ErrorCode.UserNotFound => "report.error.userGone",
        ErrorCode.TimedOut or ErrorCode.NotConnected => "forward.error.connection",
        _ => "report.error.failed"
    });

    private async Task CloseAsync() => await CloseWindow.Handle(RxVoid.Default);

    private void UpdateTexts()
    {
        foreach (var reason in Reasons)
            reason.UpdateTexts();
        this.RaisePropertyChanged(nameof(Title));
        this.RaisePropertyChanged(nameof(Summary));
        this.RaisePropertyChanged(nameof(CommentHint));
    }

    public void Dispose()
    {
        Strings.LanguageChanged -= UpdateTexts;
        SendCommand.Dispose();
        CloseCommand.Dispose();
    }
}
