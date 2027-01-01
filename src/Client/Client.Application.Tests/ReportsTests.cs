using System.Reactive.Linq;
using System.Windows.Input;
using Avalonia.Threading;
using Client.Application.Tests.Fakes;
using Client.Core.Chat;
using Client.Core.Coordinator;
using Client.Core.Moderation;
using Client.Core.Users;
using Client.ViewModels.Reports;
using Shared.Enums;
using Shared.Enums.User;
using Xunit;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.Application.Tests;

public sealed class ReportsTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Now;
    private readonly PeopleServer _server = new();
    private readonly List<string> _asked = [];
    private bool _isClosed;

    public ReportsTests()
    {
        _server.Add(2, "Ann");
        _server.Add(3, "Bob");
        _server.Permissions = Access(Permission.ManageReports | Permission.BanMembers);
    }

    private static CoordinatorPermissions Access(Permission permission) => new(
        [new RoleModel(1, "@everyone", null, 0, Permission.Default, true, 0), new RoleModel(2, "mod", null, 1, permission, false, 0)], [2], 1);

    private ReportVM Form(bool isMessage = true)
    {
        var form = new ReportVM(_server.Session, isMessage
            ? new ReportTarget(2, "Ann", null, 20, 30, "hello")
            : new ReportTarget(2, "Ann", null));
        form.CloseWindow.RegisterHandler(context => { _isClosed = true; context.SetOutput(RxVoid.Default); });
        return form;
    }

    private static void Pick(ReportVM form, ReportReason reason) => form.Pick(form.Reasons.Single(r => r.Reason == reason));

    private static void Send(ReportVM form)
    {
        // The command hears of a change a moment later, through the scheduler
        Assert.True(SpinWait.SpinUntil(() =>
        {
            Dispatcher.UIThread.RunJobs();
            return ((ICommand)form.SendCommand).CanExecute(null);
        }, TimeSpan.FromSeconds(5)));
        form.SendCommand.Execute().Wait();
    }

    private Report Add(int id, string? text = "spam", ChatKind kind = ChatKind.ServerChannel, int[]? roles = null,
        bool isClosed = false, int minutesAgo = 0, params ReportedFile[] files)
    {
        var target = new UserModel { Id = 2, Username = "Ann", CoordinatorInstanceId = "server", RoleIds = roles ?? [] };
        var time = Now.AddMinutes(-minutesAgo);
        return _server.Reports[id] = new Report(id, 2, target,
            text == null ? null : new ReportedMessage(20, 30, kind, kind == ChatKind.Direct ? null : "general", text, time, false, files),
            [new ReportComplaint(3, null, ReportReason.Abuse, "rude", time)], time, isClosed ? time : null, null);
    }

    private ReportsVM List(bool hasChannel = true)
    {
        var list = new ReportsVM(_server.Session, id => _asked.Add($"profile {id}"), (id, name) => _asked.Add($"ban {id} {name}"),
            _ => hasChannel);
        list.CloseWindow.RegisterHandler(context => { _isClosed = true; context.SetOutput(RxVoid.Default); });
        return list;
    }

    [Fact]
    public Task AForm_NeedsAReason_AndWordsForAnother() => TestUiThread.RunAsync(() =>
    {
        using var form = Form();
        Assert.False(form.CanSend);
        Pick(form, ReportReason.Spam);
        Assert.True(form.CanSend);
        Pick(form, ReportReason.Other);
        Assert.False(form.CanSend);
        Assert.Single(form.Reasons, reason => reason.IsPicked);
        form.Comment = "  ";
        Assert.False(form.CanSend);
        form.Comment = " why ";
        Send(form);

        Assert.True(form.IsSent && _isClosed);
        Assert.Null(form.BlockResult);
        Assert.Equal(["message 20/30 Other why"], _server.Sent);
        Assert.False(_server.Session.IsBlocked(2));
    });

    [Fact]
    public Task AReportOfAUser_CanBlockThemToo() => TestUiThread.RunAsync(() =>
    {
        using var form = Form(isMessage: false);
        Pick(form, ReportReason.Abuse);
        form.AlsoBlock = true;
        Send(form);

        Assert.Equal(["user 2 Abuse "], _server.Sent);
        Assert.True(form.BlockResult!.Value.IsSuccess);
        Assert.True(_server.Session.IsBlocked(2));
        using var again = Form();
        Assert.False(again.CanBlock);
    });

    [Fact]
    public Task ARefusedReport_KeepsTheFormOpen_AndBlocksNobody() => TestUiThread.RunAsync(() =>
    {
        _server.ReportError = ErrorCode.TooManyReports;
        using var form = Form();
        Pick(form, ReportReason.Spam);
        form.AlsoBlock = true;
        Send(form);

        Assert.False(form.IsSent || _isClosed || form.IsBusy);
        Assert.NotNull(form.Error);
        Assert.False(_server.Session.IsBlocked(2));
    });

    [Fact]
    public Task TheList_HasTheOpenOnesFirst_AndFoldsTheClosed() => TestUiThread.RunAsync(() =>
    {
        Add(1, minutesAgo: 9);
        Add(2, minutesAgo: 5);
        Add(3, isClosed: true);
        using var list = List();
        Assert.Equal([2, 1], list.Rows.OfType<ReportCardVM>().Select(card => card.Id));
        Assert.Equal(2, list.OpenCount);
        Assert.Equal(1, Assert.IsType<ClosedReportsTitleVM>(list.Rows[^1]).Count);

        list.ToggleClosed();
        Assert.Equal([2, 1, 3], list.Rows.OfType<ReportCardVM>().Select(card => card.Id));

        var first = list.Rows[0];
        Add(4);
        _server.Session.SetReportClosed(1, true).Wait();
        Dispatcher.UIThread.RunJobs();
        Assert.Same(first, list.Rows.OfType<ReportCardVM>().Single(card => card.Id == 2));
        Assert.Equal(2, list.OpenCount);
    });

    [Fact]
    public Task WithoutOpenReports_TheListSaysSo() => TestUiThread.RunAsync(() =>
    {
        using (var empty = List())
            Assert.True(empty.IsEmpty);
        Assert.False(_server.IsReportsFollowed);

        Add(1, isClosed: true);
        using var list = List();
        Assert.False(list.IsEmpty);
        Assert.Equal([typeof(NoOpenReportsVM), typeof(ClosedReportsTitleVM)], list.Rows.Select(row => row.GetType()));
    });

    [Fact]
    public Task ACard_OffersOnlyWhatTheRolesAllow() => TestUiThread.RunAsync(() =>
    {
        ReportCardVM Card(Report report, bool hasChannel = true) => new(_server.Session, report, _ => hasChannel);

        var card = Card(Add(1));
        Assert.True(card.CanDelete && card.CanBan && card.CanGoToMessage && !card.CanReopen);
        Assert.False(Card(Add(1), hasChannel: false).CanGoToMessage);
        Assert.False(Card(Add(1, kind: ChatKind.Direct)).CanGoToMessage);
        // As high as the moderator
        card = Card(Add(1, roles: [2]));
        Assert.False(card.CanDelete || card.CanBan);
        // Only the person is reported
        card = Card(Add(1, text: null));
        Assert.False(card.CanDelete || card.HasMessage || card.CanGoToMessage);
        Assert.True(card.CanBan);

        _server.Permissions = Access(Permission.ManageReports);
        card = Card(Add(1));
        Assert.True(card.CanDelete && !card.CanBan);

        var deleted = Card(Add(1) with { Target = null });
        Assert.True(deleted.CanDelete && !deleted.CanBan && !deleted.HasTarget);
    });

    [Fact]
    public Task TheButtonsOfACard_ReachTheServer() => TestUiThread.RunAsync(() =>
    {
        Add(1);
        using var list = List();
        var card = list.Rows.OfType<ReportCardVM>().Single();
        list.Ban(card);
        list.ViewProfile(card);
        Assert.Equal(["ban 2 Ann", "profile 2"], _asked);

        list.DeleteMessage(card).Wait();
        Assert.False(card.CanDelete || card.CanGoToMessage || card.IsBusy);
        Assert.True(card.IsOpen && card.HasDone);
        list.Close(card).Wait();
        Assert.Equal(0, list.OpenCount);
        Assert.True(card.CanReopen);

        _server.ReportError = ErrorCode.Conflict;
        list.Reopen(card).Wait();
        Assert.NotNull(list.Error);
        _server.ReportError = null;
        list.Reopen(card).Wait();
        Assert.Null(list.Error);
        Assert.Equal(1, list.OpenCount);
    });

    [Fact]
    public Task GoingToTheMessage_ClosesTheList() => TestUiThread.RunAsync(() =>
    {
        Add(1);
        using var list = List();
        list.GoToMessage(list.Rows.OfType<ReportCardVM>().Single()).Wait();
        Assert.True(_isClosed);
        Assert.Equal(30, list.GoTo!.MessageId);
    });

    [Fact]
    public Task Files_AreNamed_AndALostImageLeavesItsName() => TestUiThread.RunAsync(() =>
    {
        var card = new ReportCardVM(_server.Session, Add(1, text: "", files:
            [new ReportedFile("cat.png", "image/png", 5, "p1"), new ReportedFile("a.zip", "application/zip", 5, null)]), _ => true);
        var picture = Assert.Single(card.Pictures);
        picture.Loaded.Wait();
        Assert.Null(picture.Image);
        Assert.Equal(("cat.png", "a.zip"), (picture.FileName, card.Files));
        Assert.False(card.HasText);
    });
}
