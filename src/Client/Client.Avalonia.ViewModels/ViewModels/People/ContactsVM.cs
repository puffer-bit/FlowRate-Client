using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Client.Application.Coordinator;
using Client.Avalonia.Localization;
using Client.Core.Users;
using ReactiveUI;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.People;

/// <summary>
/// The contacts of the current user and those they blocked. Typing a name looks among all users of the server, and
/// everything that can be done with a person is in the menu of their row.
/// </summary>
public sealed class ContactsVM : ReactiveObject, IDisposable
{
    private readonly PeopleFinder _finder;
    private readonly PeopleRows _rows = new();
    private readonly Action<int> _viewProfile;

    /// <summary><see cref="PersonGroupVM"/> and <see cref="PersonVM"/>.</summary>
    public ObservableCollection<object> Rows => _rows.Items;

    /// <summary>Whom to open the direct chat with once the window is closed.</summary>
    public UserModel? ChatWith { get; private set; }

    public Interaction<RxVoid, RxVoid> CloseWindow { get; } = new();
    public ReactiveCommand<RxVoid, RxVoid> CloseCommand { get; }
    public ReactiveCommand<PersonVM, RxVoid> WriteCommand { get; }
    public ReactiveCommand<PersonVM, RxVoid> ViewProfileCommand { get; }

    /// <summary>0 for the contacts, 1 for the blocked; the index of the tab in the view.</summary>
    public int Tab
    {
        get;
        set
        {
            // The list of tabs has nothing selected for a moment while it is built
            if (value < 0 || field == value)
                return;
            this.RaiseAndSetIfChanged(ref field, value);
            Refresh();
        }
    }

    public string Search
    {
        get => _finder.Query;
        set
        {
            _finder.Query = value;
            this.RaisePropertyChanged();
        }
    }

    public int ContactCount => _finder.ContactCount;
    public int BlockedCount => _finder.BlockedCount;

    private bool IsBlockedTab => Tab == 1;
    private bool HasSearch => Search.Trim().Length > 0;

    public bool IsSearching => _finder.IsSearching && Rows.Count == 0 && !IsBlockedTab;
    public bool IsEmpty => Rows.Count == 0 && !IsSearching;

    public string EmptyTitle => Strings.Get(HasSearch ? "people.empty.search.title"
        : IsBlockedTab ? "people.empty.blocked.title"
        : "people.empty.contacts.title");

    public string EmptyText => Strings.Get(HasSearch ? "people.empty.search.text"
        : IsBlockedTab ? "people.empty.blocked.text"
        : "people.empty.contacts.text");

    /// <param name="viewProfile">Opens the profile of the user with the given id over the contacts.</param>
    public ContactsVM(ICoordinatorSession session, RelationActions relations, Action<int> viewProfile)
    {
        _viewProfile = viewProfile;
        _finder = new PeopleFinder(session) { Relations = relations };
        _finder.Changed += Refresh;
        Strings.LanguageChanged += UpdateTexts;

        CloseCommand = ReactiveCommand.CreateFromTask(CloseAsync);
        WriteCommand = ReactiveCommand.CreateFromTask<PersonVM>(person =>
        {
            ChatWith = person.User;
            return CloseAsync();
        });
        ViewProfileCommand = ReactiveCommand.Create<PersonVM>(person => _viewProfile(person.UserId));
        Refresh();
    }

    private async Task CloseAsync() => await CloseWindow.Handle(RxVoid.Default);

    private void Refresh()
    {
        if (IsBlockedTab)
            _rows.Show(false, (null, _finder.Blocked));
        else if (HasSearch)
            _rows.Show(true, ("people.group.contacts", _finder.Contacts), ("people.group.others", _finder.Others),
                ("people.group.blocked", _finder.Blocked));
        else
        {
            var contacts = _finder.Contacts.ToLookup(person => PeopleFinder.IsOnline(person.User));
            _rows.Show(true, ("people.group.online", contacts[true].ToList()),
                ("people.group.offline", contacts[false].ToList()));
        }

        RaiseState();
    }

    private void RaiseState()
    {
        this.RaisePropertyChanged(nameof(ContactCount));
        this.RaisePropertyChanged(nameof(BlockedCount));
        this.RaisePropertyChanged(nameof(IsSearching));
        this.RaisePropertyChanged(nameof(IsEmpty));
        this.RaisePropertyChanged(nameof(EmptyTitle));
        this.RaisePropertyChanged(nameof(EmptyText));
    }

    private void UpdateTexts()
    {
        _rows.UpdateTexts();
        RaiseState();
    }

    public void Dispose()
    {
        Strings.LanguageChanged -= UpdateTexts;
        _finder.Changed -= Refresh;
        _finder.Dispose();
        CloseCommand.Dispose();
        WriteCommand.Dispose();
        ViewProfileCommand.Dispose();
    }
}
