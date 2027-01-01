using Client.Application.Coordinator;
using Client.Application.Tests.Fakes;
using Client.Core.Coordinator;
using Client.Core.Moderation;
using Client.Core.Users;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Enums;
using Shared.Enums.User;
using Shared.Protocol;
using Xunit;

namespace Client.Application.Tests;

public sealed class CoordinatorSessionReportsTests
{
    private readonly FakeGateway _gateway;
    private readonly CoordinatorSession _session;

    public CoordinatorSessionReportsTests()
    {
        (var gateway, _gateway) = FakeGateway.Create();
        _gateway.Features = [ServerFeatures.Reports];
        _gateway.Roles =
        [
            new RoleModel(1, "@everyone", null, 0, Permission.Default, true, 0),
            new RoleModel(2, "moderator", null, 1, Permission.ManageReports, false, 0)
        ];
        _gateway.UserRoleIds = [2];
        _gateway.Reports[5] = Report(5);
        _session = new CoordinatorSession(gateway, new NoTrustedCertificates(), NullLoggerFactory.Instance);
    }

    private static UserModel User(int id, UserState state = UserState.Normal) => new()
    {
        Id = id, CoordinatorInstanceId = FakeGateway.CoordinatorId, Username = $"user{id}", State = state
    };

    private static Report Report(int id, int complaints = 1) => new(id, 2, User(2), null,
        Enumerable.Range(3, complaints).Select(user => new ReportComplaint(user, User(user), ReportReason.Spam, null,
            DateTimeOffset.UtcNow)).ToList(), DateTimeOffset.UtcNow, null, null);

    private Task Connect() => _session.Connect("server", 1, null, new RegisterLoginPlan());

    private UserModel Me(params int[] roles) => new()
    {
        Id = 1, CoordinatorInstanceId = FakeGateway.CoordinatorId, Username = "alice", RoleIds = roles
    };

    [Fact]
    public async Task Login_LoadsTheReports_OnceForThoseWhoManageThem()
    {
        await Connect();
        Assert.True(_session.CanManageReports);
        Assert.Equal(5, Assert.Single(_session.Reports).Id);
        Assert.Equal(1, _gateway.ReportRequests);
    }

    [Fact]
    public async Task OthersAndOldServers_AreNotAsked()
    {
        _gateway.UserRoleIds = [];
        await Connect();
        Assert.True(_session.HasReports);
        Assert.False(_session.CanManageReports);
        _gateway.Raise(new ReportChangedEvent(Report(6)));
        Assert.Empty(_session.Reports);
        Assert.Equal(0, _gateway.ReportRequests);
    }

    [Fact]
    public async Task AServerWithoutTheFeature_TakesNoReports()
    {
        _gateway.Features = [];
        await Connect();
        Assert.False(_session.HasReports);
        Assert.Equal(ErrorCode.FeatureDisabled, (await _session.ReportUser(2, ReportReason.Spam, null)).Error);
        Assert.Equal(0, _gateway.ReportRequests);
    }

    [Fact]
    public async Task TheRight_ComesAndGoes_WithTheRole()
    {
        await Connect();
        _gateway.Raise(new UserUpdatedEvent(Me()));
        Assert.False(_session.CanManageReports);
        Assert.Empty(_session.Reports);

        _gateway.Raise(new UserUpdatedEvent(Me(2)));
        Assert.Single(_session.Reports);
        Assert.Equal(2, _gateway.ReportRequests);
    }

    [Fact]
    public async Task AReportThatCameWhileTheListWasOnItsWay_IsNotLost()
    {
        var ready = new TaskCompletionSource();
        _gateway.ReportsReady = ready.Task;
        await Connect();
        _gateway.Raise(new ReportChangedEvent(Report(5, complaints: 2)));
        _gateway.Raise(new ReportChangedEvent(Report(6)));
        ready.SetResult();

        Assert.True(SpinWait.SpinUntil(() => _session.Reports.Count == 2, TimeSpan.FromSeconds(5)));
        Assert.Equal(2, _session.Reports.Single(report => report.Id == 5).Complaints.Count);
    }

    [Fact]
    public async Task AReport_FollowsItsChangesAndTheReportedUser()
    {
        await Connect();
        var changes = 0;
        _session.ReportsChanged += () => changes++;

        Assert.True((await _session.SetReportClosed(5, true)).IsSuccess);
        Assert.False(_session.Reports.Single().IsOpen);
        _gateway.Raise(new UserUpdatedEvent(User(2, UserState.Banned)));
        Assert.Equal(UserState.Banned, _session.Reports.Single().Target!.State);
        _gateway.Raise(new UserUpdatedEvent(User(9)));
        _gateway.Raise(new UserDeletedEvent(2));
        Assert.Null(_session.Reports.Single().Target);
        Assert.Equal(3, changes);
    }
}
