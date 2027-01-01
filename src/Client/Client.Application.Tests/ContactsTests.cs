using System.Reactive.Linq;
using Avalonia.Threading;
using Client.Application.Tests.Fakes;
using Client.Avalonia.Localization;
using Client.Core.Users;
using Client.ViewModels.Dialogs;
using Client.ViewModels.People;
using Shared.Enums.User;
using Xunit;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.Application.Tests;

public sealed class ContactsTests
{
    private readonly PeopleServer _server = new();
    private readonly List<MessageBoxVM> _asked = [];
    private Result _answer = Result.Yes;

    private ContactsVM Open() => new(_server.Session, new RelationActions(() => _server.Session, box =>
    {
        _asked.Add(box);
        return Task.FromResult(_answer);
    }), _ => { });

    private static string[] Rows(ContactsVM contacts) => contacts.Rows
        .Select(row => row is PersonGroupVM group ? $"[{group.TitleKey}:{group.Count}]" : ((PersonVM)row).Name).ToArray();

    /// <summary>
    /// Waits for the pause in typing and the answer of the server. The timers of the dispatcher tick only while it
    /// runs a loop of its own.
    /// </summary>
    private static void Until(Func<bool> condition)
    {
        var frame = new DispatcherFrame();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        using var check = new Timer(_ => Dispatcher.UIThread.Post(() =>
            frame.Continue = !condition() && DateTime.UtcNow < deadline), null, 10, 10);
        Dispatcher.UIThread.PushFrame(frame);
        Assert.True(condition());
    }

    [Fact]
    public Task Contacts_AreGroupedByPresence_AndTheBlockedStandApart() => TestUiThread.RunAsync(() =>
    {
        _server.AddContact(2, "Zoe");
        _server.AddContact(3, "Ann");
        _server.AddContact(4, "Bob", UserStatus.Offline);
        _server.AddBlocked(5, "Eve");
        _server.Add(6, "Stranger");
        using var contacts = Open();

        Assert.Equal(["[people.group.online:2]", "Ann", "Zoe", "[people.group.offline:1]", "Bob"], Rows(contacts));
        Assert.Equal((3, 1), (contacts.ContactCount, contacts.BlockedCount));

        contacts.Tab = 1;
        Assert.Equal(["Eve"], Rows(contacts));
        Assert.Empty(_server.Searches);
    });

    [Fact]
    public Task Search_LooksAmongAllUsers_InSectionsOfTheirOwn() => TestUiThread.RunAsync(() =>
    {
        _server.AddContact(2, "Alex");
        _server.AddBlocked(3, "Alexa");
        _server.Add(4, "Alexander");
        _server.Add(5, "Bob");
        using var contacts = Open();

        contacts.Search = "ale";
        // Those known are there at once
        Assert.Equal(["[people.group.contacts:1]", "Alex", "[people.group.blocked:1]", "Alexa"], Rows(contacts));

        Until(() => contacts.Rows.Count == 6);
        Assert.Equal(["[people.group.contacts:1]", "Alex", "[people.group.others:1]", "Alexander",
            "[people.group.blocked:1]", "Alexa"], Rows(contacts));
        Assert.InRange(Assert.Single(_server.Searches).Limit, 1, 20);
    });

    [Fact]
    public Task Blocking_AsksFirst_AndMovesThePerson() => TestUiThread.RunAsync(() =>
    {
        _server.AddContact(2, "Ann");
        using var contacts = Open();
        var ann = contacts.Rows.OfType<PersonVM>().Single();
        Assert.True(ann.CanBlock);
        Assert.False(ann.CanUnblock);

        _answer = Result.No;
        ann.Block().Wait();
        Assert.False(_server.Session.IsBlocked(2));

        _answer = Result.Yes;
        ann.Block().Wait();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, _asked.Count);
        Assert.Empty(contacts.Rows);
        Assert.True(contacts.IsEmpty);
        Assert.Equal((0, 1), (contacts.ContactCount, contacts.BlockedCount));

        contacts.Tab = 1;
        Assert.Same(ann, Assert.Single(contacts.Rows));
        Assert.Equal((false, false, true), (ann.CanWrite, ann.CanBlock, ann.CanUnblock));
        // Unblocking needs no question and brings the contact back
        ann.Unblock().Wait();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, _asked.Count);
        contacts.Tab = 0;
        Assert.Contains(ann, contacts.Rows);
    });

    [Fact]
    public Task Writing_ClosesTheContacts_AndTellsWhomTo() => TestUiThread.RunAsync(() =>
    {
        var user = _server.AddContact(2, "Ann");
        using var contacts = Open();
        var isClosed = false;
        using var close = contacts.CloseWindow.RegisterHandler(context =>
        {
            isClosed = true;
            context.SetOutput(RxVoid.Default);
        });

        contacts.WriteCommand.Execute(contacts.Rows.OfType<PersonVM>().Single()).Wait();

        Assert.True(isClosed);
        Assert.Same(user, contacts.ChatWith);
    });

    [Fact]
    public Task EmptyTexts_FollowTheTab() => TestUiThread.RunAsync(() =>
    {
        using var contacts = Open();
        Assert.True(contacts.IsEmpty);
        Assert.Equal(Strings.Get("people.empty.contacts.title"), contacts.EmptyTitle);
        contacts.Tab = 1;
        Assert.Equal(Strings.Get("people.empty.blocked.title"), contacts.EmptyTitle);
    });
}
