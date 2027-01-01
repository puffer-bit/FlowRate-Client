using System.Reactive.Linq;
using System.Windows.Input;
using Avalonia.Threading;
using Client.Application.Tests.Fakes;
using Client.Core.Sessions;
using Client.Core.Users;
using Client.ViewModels.People;
using Client.ViewModels.Sessions.Create;
using Shared.Enums;
using Shared.Enums.User;
using Shared.Validation;
using Xunit;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.Application.Tests;

public sealed class CreateSessionTests
{
    private readonly PeopleServer _server = new();
    private bool _isClosed;

    private CreateSessionWindowVM Open(CreateStep start = CreateStep.Person, ChatSessionModel? group = null)
    {
        var form = new CreateSessionWindowVM(_server.Session, new CreateSessionOptions { Start = start, EditedGroup = group });
        form.CloseWindow.RegisterHandler(context =>
        {
            _isClosed = true;
            context.SetOutput(RxVoid.Default);
        });
        form.LoadAsync().Wait();
        return form;
    }

    private static PersonVM Row(CreateSessionWindowVM form, string name) =>
        form.People.OfType<PersonVM>().Single(person => person.Name == name);

    private static void Submit(CreateSessionWindowVM form)
    {
        // The command hears that its last run has ended a moment later, through the scheduler
        Assert.True(SpinWait.SpinUntil(() => CanSubmit(form), TimeSpan.FromSeconds(5)));
        form.SubmitCommand.Execute().Wait();
    }

    private static bool CanSubmit(CreateSessionWindowVM form)
    {
        Dispatcher.UIThread.RunJobs();
        return ((ICommand)form.SubmitCommand).CanExecute(null);
    }

    private NewChatSessionOptions CreatedChat => (NewChatSessionOptions)Assert.Single(_server.Created).Options;

    [Fact]
    public Task AClickOnAPerson_OpensTheDirectChat() => TestUiThread.RunAsync(() =>
    {
        _server.AddContact(2, "Ann");
        using var form = Open();
        Assert.False(form.HasSubmit);
        Assert.True(form.ShowsNewGroup);

        form.PickCommand.Execute(Row(form, "Ann")).Wait();

        Assert.Equal(ChatKind.Direct, CreatedChat.Kind);
        Assert.Equal([2], CreatedChat.MemberIds!);
        Assert.NotNull(form.CreatedSession);
        Assert.True(_isClosed);
    });

    [Fact]
    public Task AGroup_IsMadeInTwoSteps_AndCalledAfterItsMembers() => TestUiThread.RunAsync(() =>
    {
        _server.AddContact(2, "Ann");
        _server.AddContact(3, "Bob");
        using var form = Open();
        form.StartGroupCommand.Execute().Wait();
        Assert.True(form.IsMembersStep);
        Assert.False(CanSubmit(form));

        form.PickCommand.Execute(Row(form, "Bob")).Wait();
        form.PickCommand.Execute(Row(form, "Ann")).Wait();
        Assert.True(Row(form, "Ann").IsPicked);
        Submit(form);
        Assert.True(form.IsGroupStep);
        Assert.Empty(_server.Created);
        Assert.Equal("Bob, Ann", form.AutoName);
        Submit(form);

        Assert.Equal("Bob, Ann", _server.Created[0].Name);
        Assert.Equal(ChatKind.Group, CreatedChat.Kind);
        Assert.Equal([3, 2], CreatedChat.MemberIds!);
        Assert.True(_isClosed);
    });

    [Fact]
    public Task Back_KeepsTheMembers_AndTheFirstStepForgetsThem() => TestUiThread.RunAsync(() =>
    {
        _server.AddContact(2, "Ann");
        using var form = Open();
        Assert.False(form.CanGoBack);
        form.StartGroupCommand.Execute().Wait();
        form.PickCommand.Execute(Row(form, "Ann")).Wait();
        Submit(form);

        form.BackCommand.Execute().Wait();
        Assert.True(form.IsMembersStep);
        Assert.Single(form.PickedMembers);

        form.BackCommand.Execute().Wait();
        Assert.Equal(CreateStep.Person, form.Step);
        Assert.Empty(form.PickedMembers);
        Assert.False(form.CanGoBack);
    });

    [Fact]
    public Task Picking_KeepsTheSearch() => TestUiThread.RunAsync(() =>
    {
        _server.AddContact(2, "Ann");
        _server.AddContact(3, "Bob");
        using var form = Open(CreateStep.Members);
        form.SearchQuery = "bo";

        form.PickCommand.Execute(Row(form, "Bob")).Wait();

        Assert.Equal("bo", form.SearchQuery);
        Assert.True(Assert.Single(form.People.OfType<PersonVM>()).IsPicked);
        form.PickCommand.Execute(Row(form, "Bob")).Wait();
        Assert.Empty(form.PickedMembers);
        Assert.False(Row(form, "Bob").IsPicked);
    });

    [Fact]
    public Task APickedMember_OutsideTheContacts_StaysInTheListWithoutASearch() => TestUiThread.RunAsync(() =>
    {
        _server.AddContact(2, "Ann");
        _server.Add(3, "Bob");
        using var form = Open(CreateStep.Group, Group(1, 3));
        form.AddMembers();

        Assert.True(Row(form, "Bob").IsPicked);
        Assert.False(Row(form, "Ann").IsPicked);

        form.PickCommand.Execute(Row(form, "Bob")).Wait();
        Assert.Equal("Ann", Assert.Single(form.People.OfType<PersonVM>()).Name);
    });

    [Fact]
    public Task ABlockedUser_IsFoundButNotPicked() => TestUiThread.RunAsync(() =>
    {
        _server.AddBlocked(2, "Eve");
        using var form = Open(CreateStep.Members);
        form.SearchQuery = "eve";
        var eve = Row(form, "Eve");
        Assert.False(eve.CanPick);
        Assert.False(eve.ShowsCheck);

        form.PickFirstAsync().Wait();
        form.PickCommand.Execute(eve).Wait();

        Assert.Empty(form.PickedMembers);
    });

    [Fact]
    public Task AFullGroup_TakesNobodyElse_UntilSomebodyIsTakenOut() => TestUiThread.RunAsync(() =>
    {
        for (var id = 2; id <= Limits.GroupMembersMaxCount + 1; id++)
            _server.AddContact(id, $"Peer {id}");
        using var form = Open(CreateStep.Members);
        for (var i = 0; i < Limits.GroupMembersMaxCount - 1; i++)
            form.PickCommand.Execute(form.People.OfType<PersonVM>().First(person => !person.IsPicked)).Wait();

        Assert.Equal(Limits.GroupMembersMaxCount - 1, form.PickedMembers.Count);
        var left = Assert.Single(form.People.OfType<PersonVM>(), person => !person.IsPicked);
        Assert.False(left.CanPick);

        form.PickCommand.Execute(form.PickedMembers[^1]).Wait();
        Assert.True(left.CanPick);
    });

    [Fact]
    public Task AFailure_KeepsTheFormAndShowsTheError() => TestUiThread.RunAsync(() =>
    {
        _server.AddContact(2, "Ann");
        _server.CreateError = ErrorCode.Internal;
        using var form = Open(CreateStep.Members);
        form.PickCommand.Execute(Row(form, "Ann")).Wait();
        Submit(form);
        form.GroupName = "Friends";
        Submit(form);

        Assert.Contains(nameof(ErrorCode.Internal), form.GeneralError);
        Assert.Null(form.CreatedSession);
        Assert.Equal("Friends", form.GroupName);
        Assert.Single(form.PickedMembers);
        Assert.False(_isClosed);
    });

    [Fact]
    public Task AServerWithoutContacts_ShowsItsUsersAtOnce() => TestUiThread.RunAsync(() =>
    {
        _server.HasRelations = false;
        _server.Add(2, "Peer");
        using var form = Open();

        // The current user is not among them
        Assert.Equal("Peer", Assert.IsType<PersonVM>(Assert.Single(form.People)).Name);
        Assert.InRange(Assert.Single(_server.Searches).Limit, 1, 20);
    });

    private static ChatSessionModel Group(params int[] members) => new()
    {
        Id = 9, Name = "Old name", SessionType = SessionType.Chat, CreatorUserId = 1, OwnerUserId = 1,
        Kind = ChatKind.Group, MemberIds = members
    };

    [Fact]
    public Task EditingAGroup_ChangesNameMembersAndOwner() => TestUiThread.RunAsync(() =>
    {
        _server.AddContact(2, "Ann");
        _server.Add(3, "Bob");
        _server.AddContact(4, "Carl");
        using var form = Open(CreateStep.Group, Group(1, 2, 3));
        Assert.True(form.IsEditingGroup);
        Assert.Equal("Old name", form.GroupName);
        Assert.True(form.CurrentMember.IsOwner);

        form.PickCommand.Execute(form.PickedMembers.Single(member => member.Name == "Bob")).Wait();
        form.AddMembers();
        form.PickCommand.Execute(Row(form, "Carl")).Wait();
        Submit(form);
        Assert.True(form.IsGroupStep);

        form.MakeOwner(form.PickedMembers.Single(member => member.Name == "Ann"));
        Assert.False(form.PickedMembers.Single(member => member.Name == "Ann").CanRemove);
        Assert.False(form.CurrentMember.CanRemove);
        form.GroupName = "New name";
        Submit(form);

        var changed = _server.Changed!.Value;
        Assert.Equal((9, "New name", 2), (changed.GroupId, changed.Name, changed.Owner));
        Assert.Equal([1, 2, 4], changed.Members);
        Assert.True(_isClosed);
    });

    [Fact]
    public Task ADeletedMember_IsShownInTheGroup_AndCannotOwnIt() => TestUiThread.RunAsync(() =>
    {
        using var form = Open(CreateStep.Group, Group(1, 8));
        var deleted = Assert.Single(form.PickedMembers);

        Assert.True(deleted.IsDeleted);
        Assert.True(deleted.CanRemove);
        Assert.False(deleted.CanBecomeOwner);
    });

    [Theory]
    [InlineData("Ann", "Ann")]
    [InlineData("Ann,Bob,Carl", "Ann, Bob, Carl")]
    [InlineData("Maximilianus the First,Bob", "Maximilianu…, Bob")]
    public void AutoName_ListsTheFirstMembers(string names, string expected) =>
        Assert.Equal(expected, GroupNames.FromMembers(names.Split(',')));

    [Fact]
    public void AutoName_FitsTheLimit_WithManyLongNames()
    {
        var names = Enumerable.Repeat("Maximilianus the First 😀", 99).ToList();
        var name = GroupNames.FromMembers(names);

        Assert.InRange(name.Length, 1, Limits.SessionNameMaxLength);
        Assert.Contains("96", name);
    }
}
