using System;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading.Tasks;
using Client.Avalonia.Localization;
using Client.Core.Sessions;
using Client.ViewModels.People;
using ReactiveUI;
using Shared.Enums;
using Shared.Validation;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Create;

// The list of people: one to write to, or the members of a group
public sealed partial class CreateSessionWindowVM
{
    private readonly PeopleRows _rows = new();
    private PeopleFinder _people;

    /// <summary><see cref="PersonGroupVM"/> and <see cref="PersonVM"/>.</summary>
    public ObservableCollection<object> People => _rows.Items;

    /// <summary>The members of the group besides the current user, in the order they were picked.</summary>
    public ObservableCollection<PersonVM> PickedMembers { get; } = [];

    /// <summary>Picks a person: opens the direct chat with them, or puts them into the group and takes them out.</summary>
    public ReactiveCommand<PersonVM, RxVoid> PickCommand { get; private set; }
    public ReactiveCommand<RxVoid, RxVoid> StartGroupCommand { get; private set; }

    public string SearchQuery
    {
        get => _people.Query;
        set
        {
            _people.Query = value;
            this.RaisePropertyChanged();
        }
    }

    private bool HasSearch => SearchQuery.Trim().Length > 0;

    public bool ShowsNewGroup => Step == CreateStep.Person && !HasSearch;

    public bool IsSearching => _people.IsSearching && People.Count == 0;
    public bool IsEmpty => People.Count == 0 && !IsSearching;
    public string EmptyTitle => Strings.Get(HasSearch ? "people.empty.search.title" : "people.empty.contacts.title");
    public string EmptyText => Strings.Get(HasSearch ? "people.empty.search.text" : "createSession.empty.text");

    // The owner takes one place of the group and is not among the picked
    private bool IsFull => PickedMembers.Count >= Limits.GroupMembersMaxCount - 1;

    [MemberNotNull(nameof(_people), nameof(PickCommand), nameof(StartGroupCommand))]
    private void InitializePeople(IObservable<bool> idle)
    {
        _people = new PeopleFinder(_coordinatorSession);
        _people.Changed += RefreshPeople;
        PickCommand = ReactiveCommand.CreateFromTask<PersonVM>(PickAsync, idle);
        StartGroupCommand = ReactiveCommand.Create(() => GoTo(CreateStep.Members), idle);
        _disposables.Add(PickCommand);
        _disposables.Add(StartGroupCommand);
        PickedMembers.CollectionChanged += (_, _) => RaiseMembers();
    }

    /// <summary>Enter in the search field takes the first person found.</summary>
    public Task PickFirstAsync() => _rows.FirstToPick is { } first && !IsBusy ? PickAsync(first) : Task.CompletedTask;

    private Task PickAsync(PersonVM person)
    {
        if (Step == CreateStep.Person)
            return person.CanPick ? RunAsync(() => OpenDirectChatAsync(person)) : Task.CompletedTask;

        ToggleMember(person);
        return Task.CompletedTask;
    }

    private void ToggleMember(PersonVM person)
    {
        if (PickedMembers.FirstOrDefault(member => member.UserId == person.UserId) is { } picked)
        {
            if (!picked.CanRemove)
                return;
            PickedMembers.Remove(picked);
        }
        else if (person.CanPick)
            PickedMembers.Add(person);
        else
            return;

        RefreshPeople();
        // Nobody is left to make a group with
        if (Step == CreateStep.Group && !IsEditingGroup && PickedMembers.Count == 0)
            GoTo(CreateStep.Members);
    }

    private async Task<bool> OpenDirectChatAsync(PersonVM person)
    {
        var result = await _coordinatorSession.CreateConversation(new NewSessionModel("Direct",
            _coordinatorSession.GetCurrentUser().Id,
            new NewChatSessionOptions(Kind: ChatKind.Direct, MemberIds: [person.UserId])));
        if (result.IsSuccess)
        {
            CreatedSession = result.Value;
            return true;
        }

        GeneralError = Strings.Format("createSession.chatNotCreated", ("reason", result.Result));
        return false;
    }

    private void RefreshPeople()
    {
        if (!IsPeopleStep)
            return;

        // Somebody picked from a search stays in sight after it, so the check can be taken off
        var contacts = _people.Contacts;
        var others = _people.Others;
        if (!HasSearch)
            others = [..others, ..PickedMembers.Except(contacts).Except(others)];

        // Without contacts on the server everybody stands in one list
        if (!_people.HasContacts)
            _rows.Show(false, (null, others));
        else if (HasSearch)
            _rows.Show(false, ("people.group.contacts", contacts), ("people.group.others", others),
                ("people.group.blocked", _people.Blocked));
        else
            _rows.Show(false, ("people.group.contacts", contacts), ("people.group.others", others));

        foreach (var person in People.OfType<PersonVM>())
        {
            var member = PickedMembers.FirstOrDefault(member => member.UserId == person.UserId);
            person.IsPicked = member != null;
            person.CanPick = member != null ? member.CanRemove : !person.IsBlocked && !(IsMembersStep && IsFull);
            person.ShowsCheck = IsMembersStep && (person.IsPicked || !person.IsBlocked);
        }

        RaisePeople();
    }

    private void RaisePeople()
    {
        this.RaisePropertyChanged(nameof(SearchQuery));
        this.RaisePropertyChanged(nameof(ShowsNewGroup));
        this.RaisePropertyChanged(nameof(IsSearching));
        this.RaisePropertyChanged(nameof(IsEmpty));
        this.RaisePropertyChanged(nameof(EmptyTitle));
        this.RaisePropertyChanged(nameof(EmptyText));
    }

    private void RaiseMembers()
    {
        this.RaisePropertyChanged(nameof(PickedMembers));
        this.RaisePropertyChanged(nameof(SubmitText));
        this.RaisePropertyChanged(nameof(MembersText));
        this.RaisePropertyChanged(nameof(AutoName));
        this.RaisePropertyChanged(nameof(ShownGroupName));
    }
}
