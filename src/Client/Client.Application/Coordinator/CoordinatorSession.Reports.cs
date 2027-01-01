using System.Collections.Immutable;
using Client.Application.Ports;
using Client.Core.Chat;
using Client.Core.Coordinator;
using Client.Core.Moderation;
using Client.Core.Users;
using Shared.Enums;
using Shared.Protocol;

namespace Client.Application.Coordinator;

/// <summary>Reports to the moderators, and the list of them for those who manage reports.</summary>
public sealed partial class CoordinatorSession
{
    // Replaced whole under the lock, read from any thread
    private readonly Lock _reportsLock = new();
    private ImmutableDictionary<int, Report> _reports = ImmutableDictionary<int, Report>.Empty;

    // Reports that came while the list was on its way: it may have been made before them
    private Dictionary<int, Report>? _reportsSinceRequest;
    private int _reportsRequest;
    private bool _managedReports;

    public event Action? ReportsChanged;

    public bool HasReports =>
        CoordinatorModel?.Features.Contains(ServerFeatures.Reports) == true && _currentUser?.IsBot != true;

    public bool CanManageReports => HasReports && Permissions.Has(Permission.ManageReports);

    public IReadOnlyCollection<Report> Reports => _reports.Values.ToList();

    public Task<RequestResult> ReportMessage(int chatId, int messageId, ReportReason reason, string? comment) =>
        HasReports
            ? SendAsync(() => _gateway.ReportMessage(chatId, messageId, reason, comment))
            : Task.FromResult<RequestResult>(ErrorCode.FeatureDisabled);

    public Task<RequestResult> ReportUser(int userId, ReportReason reason, string? comment) =>
        HasReports
            ? SendAsync(() => _gateway.ReportUser(userId, reason, comment))
            : Task.FromResult<RequestResult>(ErrorCode.FeatureDisabled);

    public Task<RequestResult> SetReportClosed(int reportId, bool isClosed) =>
        ChangeReportAsync(() => _gateway.SetReportClosed(reportId, isClosed));

    public Task<RequestResult> DeleteReportedMessage(int reportId) =>
        ChangeReportAsync(() => _gateway.DeleteReportedMessage(reportId));

    public Task<MediaTransferResult> DownloadReportPreview(string previewId, Stream destination,
        CancellationToken cancellationToken = default) =>
        _gateway.DownloadReportPreview(previewId, destination, cancellationToken);

    private async Task<RequestResult> ChangeReportAsync(Func<Task<Report>> send)
    {
        var response = await SendAsync(send);
        // The notification about the same change may come before the answer or after it
        if (response.Value is { } report)
            ApplyReport(report);
        return response.Result;
    }

    /// <summary>Loads the reports after the login, and when the right to manage them comes; forgets them with it.</summary>
    /// <param name="isLogin">What is known may be out of date, as the connection was lost for a while.</param>
    private void FollowReports(bool isLogin)
    {
        int request;
        lock (_reportsLock)
        {
            var canManage = CanManageReports;
            if (!isLogin && canManage == _managedReports)
                return;
            _managedReports = canManage;
            request = ++_reportsRequest;
            _reportsSinceRequest = canManage ? [] : null;
            if (!canManage)
                _reports = _reports.Clear();
        }

        ReportsChanged?.Invoke();
        if (_managedReports)
            _ = LoadReportsAsync(request);
    }

    private async Task LoadReportsAsync(int request)
    {
        IReadOnlyList<Report>? loaded = null;
        try
        {
            loaded = await _gateway.GetReports();
        }
        catch (RequestFailedException exception)
        {
            LogReportsNotLoaded(LogName, exception.Code);
        }
        catch (TimeoutException)
        {
            LogReportsNotLoaded(LogName, ErrorCode.TimedOut);
        }

        lock (_reportsLock)
        {
            // The right was taken away meanwhile, or the list is asked for again
            if (request != _reportsRequest)
                return;
            if (loaded != null)
                _reports = loaded.ToImmutableDictionary(report => report.Id).SetItems(_reportsSinceRequest ?? []);
            _reportsSinceRequest = null;
        }

        ReportsChanged?.Invoke();
    }

    private void ApplyReport(Report report)
    {
        lock (_reportsLock)
        {
            if (!_managedReports)
                return;
            _reports = _reports.SetItem(report.Id, report);
            if (_reportsSinceRequest != null)
                _reportsSinceRequest[report.Id] = report;
        }

        ReportsChanged?.Invoke();
    }

    /// <summary>The reported user follows their name, avatar, roles and bans; null for a deleted one.</summary>
    private void UpdateReportedUser(int userId, UserModel? user)
    {
        lock (_reportsLock)
        {
            var changed = _reports.Where(pair => pair.Value.TargetUserId == userId)
                .Select(pair => KeyValuePair.Create(pair.Key, pair.Value with { Target = user })).ToList();
            if (changed.Count == 0)
                return;
            _reports = _reports.SetItems(changed);
        }

        ReportsChanged?.Invoke();
    }
}
