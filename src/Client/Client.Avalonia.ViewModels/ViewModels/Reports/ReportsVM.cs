using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Application.Coordinator;
using Client.Avalonia.Localization;
using Client.Core.Coordinator;
using Client.Core.Moderation;
using Client.ViewModels.People;
using ReactiveUI;
using Shared.Enums;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Reports;

/// <summary>Stands above the closed reports when there is no open one.</summary>
public sealed class NoOpenReportsVM;

/// <summary>The row the closed reports are folded under.</summary>
public sealed class ClosedReportsTitleVM : ReactiveObject
{
    public int Count
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            UpdateTexts();
        }
    }

    public bool IsExpanded { get; set => this.RaiseAndSetIfChanged(ref field, value); }
    public string Text => Strings.Format("report.closed", ("count", Count));
    public void UpdateTexts() => this.RaisePropertyChanged(nameof(Text));
}

/// <summary>The reports of users, for those who manage them: the open ones, and the closed ones folded below.</summary>
public sealed class ReportsVM : ReactiveObject, IDisposable
{
    private readonly ICoordinatorSession _session;
    private readonly Action<int> _viewProfile;
    private readonly Action<int, string> _ban;
    private readonly Func<int, bool> _hasChannel;
    private readonly Dictionary<int, ReportCardVM> _cards = [];
    private readonly NoOpenReportsVM _noOpen = new();
    private readonly ClosedReportsTitleVM _closedTitle = new();
    private bool _isDisposed;

    /// <summary><see cref="ReportCardVM"/>, <see cref="NoOpenReportsVM"/> and <see cref="ClosedReportsTitleVM"/>.</summary>
    public ObservableCollection<object> Rows { get; } = [];

    public int OpenCount { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public bool IsEmpty => Rows.Count == 0;

    /// <summary>Why the server did not take the last change.</summary>
    public string? Error { get; private set => this.RaiseAndSetIfChanged(ref field, value); }

    /// <summary>The message to show once the window is closed.</summary>
    public ReportedMessage? GoTo { get; private set; }

    public ReactiveCommand<RxVoid, RxVoid> CloseCommand { get; }
    public Interaction<RxVoid, RxVoid> CloseWindow { get; } = new();

    /// <param name="viewProfile">Opens the profile of a user over the reports.</param>
    /// <param name="ban">Asks about the ban of a user, by their id and name, and bans them.</param>
    /// <param name="hasChannel">Whether the current user sees the channel with the given id.</param>
    public ReportsVM(ICoordinatorSession session, Action<int> viewProfile, Action<int, string> ban,
        Func<int, bool> hasChannel)
    {
        _session = session;
        _viewProfile = viewProfile;
        _ban = ban;
        _hasChannel = hasChannel;
        CloseCommand = ReactiveCommand.CreateFromTask(CloseAsync);
        session.ReportsChanged += OnReportsChanged;
        session.PermissionsChanged += OnPermissionsChanged;
        Strings.LanguageChanged += RefreshCards;
        Refresh();
    }

    public void ToggleClosed()
    {
        _closedTitle.IsExpanded = !_closedTitle.IsExpanded;
        Refresh();
    }

    public Task DeleteMessage(ReportCardVM card) => ChangeAsync(card, () => _session.DeleteReportedMessage(card.Id));
    public Task Close(ReportCardVM card) => ChangeAsync(card, () => _session.SetReportClosed(card.Id, true));
    public Task Reopen(ReportCardVM card) => ChangeAsync(card, () => _session.SetReportClosed(card.Id, false));
    public void Ban(ReportCardVM card) => _ban(card.Report.TargetUserId, card.TargetName);
    public void ViewProfile(ReportCardVM card) => _viewProfile(card.Report.TargetUserId);

    public Task GoToMessage(ReportCardVM card)
    {
        GoTo = card.Report.Message;
        return CloseAsync();
    }

    private async Task ChangeAsync(ReportCardVM card, Func<Task<RequestResult>> change)
    {
        if (card.IsBusy)
            return;

        Error = null;
        card.IsBusy = true;
        try
        {
            var result = await change();
            // A rejection is told about on its own
            if (!result.IsSuccess && !result.IsRejected)
                Error = Strings.Get(result.Error switch
                {
                    ErrorCode.Conflict => "report.error.openAnother",
                    ErrorCode.ReportNotFound => "report.error.reportGone",
                    ErrorCode.TimedOut or ErrorCode.NotConnected => "forward.error.connection",
                    _ => "report.error.failed"
                });
        }
        finally
        {
            card.IsBusy = false;
        }

        // The session has the changed report; its event comes later, through the dispatcher
        Refresh();
    }

    private async Task CloseAsync() => await CloseWindow.Handle(RxVoid.Default);

    // Both are raised on any thread
    private void OnReportsChanged() => Dispatcher.UIThread.Post(Refresh);
    private void OnPermissionsChanged(CoordinatorPermissions permissions) => Dispatcher.UIThread.Post(RefreshCards);

    private void RefreshCards()
    {
        _closedTitle.UpdateTexts();
        foreach (var card in _cards.Values)
            card.Refresh();
    }

    private void Refresh()
    {
        if (_isDisposed)
            return;

        var reports = _session.Reports;
        foreach (var gone in _cards.Keys.Except(reports.Select(report => report.Id)).ToList())
            _cards.Remove(gone);

        var open = reports.Where(report => report.IsOpen).OrderByDescending(report => report.CreatedAt)
            .ThenByDescending(report => report.Id).ToList();
        var closed = reports.Where(report => !report.IsOpen).OrderByDescending(report => report.ClosedAt)
            .ThenByDescending(report => report.Id).ToList();
        // A card that is folded away is not made until it is shown, as it fetches its images
        foreach (var report in closed)
            if (_cards.TryGetValue(report.Id, out var card))
                card.Update(report);

        var rows = new List<object>(open.Select(CardOf));
        if (closed.Count > 0)
        {
            if (open.Count == 0)
                rows.Add(_noOpen);
            _closedTitle.Count = closed.Count;
            rows.Add(_closedTitle);
            if (_closedTitle.IsExpanded)
                rows.AddRange(closed.Select(CardOf));
        }

        PeopleRows.Sync(Rows, rows);
        OpenCount = open.Count;
        this.RaisePropertyChanged(nameof(IsEmpty));
    }

    private ReportCardVM CardOf(Report report)
    {
        if (_cards.TryGetValue(report.Id, out var card))
            card.Update(report);
        else
            _cards[report.Id] = card = new ReportCardVM(_session, report, _hasChannel);
        return card;
    }

    public void Dispose()
    {
        _isDisposed = true;
        _session.ReportsChanged -= OnReportsChanged;
        _session.PermissionsChanged -= OnPermissionsChanged;
        Strings.LanguageChanged -= RefreshCards;
        CloseCommand.Dispose();
    }
}
