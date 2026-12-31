using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Application.Coordinator;
using Client.Core.Users;
using Shared.Enums.User;

namespace Client.ViewModels.People;

/// <summary>
/// Finds people for the contacts and for a new chat: the contacts and the blocked users are known at once, everybody
/// else on the server is searched for as a name is typed. Used on the UI thread.
/// </summary>
public sealed class PeopleFinder : IDisposable
{
    // The most the server returns for one search
    private const int SearchLimit = 20;
    private static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(250);

    private readonly ICoordinatorSession _session;
    private readonly DispatcherTimer _typing;
    private readonly Dictionary<int, PersonVM> _people = [];
    private IReadOnlyList<UserModel> _found = [];
    private int _searchVersion;
    private bool _isDisposed;

    /// <summary>The lists have changed: a search answered, or somebody was added, blocked or renamed.</summary>
    public event Action? Changed;

    /// <summary>For the menus of the people, where they have one.</summary>
    public RelationActions? Relations { get; init; }

    public PeopleFinder(ICoordinatorSession session)
    {
        _session = session;
        _typing = new DispatcherTimer { Interval = TypingPause };
        _typing.Tick += OnTypingPaused;
        session.UserRelationsChanged += OnRelationsChanged;
        session.UserUpdated += OnUserUpdated;
    }

    /// <summary>The server keeps contacts. Without them a list shows some users of the server at once.</summary>
    public bool HasContacts => _session.HasUserRelations;

    /// <summary>The server has not answered the last search yet.</summary>
    public bool IsSearching { get; private set; }

    public string Query
    {
        get;
        set
        {
            value ??= string.Empty;
            if (field == value)
                return;
            field = value;
            _searchVersion++;
            _typing.Stop();
            IsSearching = NeedsServer;
            if (IsSearching)
                _typing.Start();
            Changed?.Invoke();
        }
    } = string.Empty;

    private bool NeedsServer => Query.Trim().Length > 0 || !HasContacts;

    public int ContactCount => _session.UserRelations.Count(relation => relation is { IsContact: true, IsBlocked: false });
    public int BlockedCount => _session.UserRelations.Count(relation => relation.IsBlocked);

    /// <summary>The contacts that match what is typed; a blocked one is among the blocked.</summary>
    public IReadOnlyList<PersonVM> Contacts =>
        Sort(Related.Where(user => _session.IsContact(user.Id) && !_session.IsBlocked(user.Id)));

    public IReadOnlyList<PersonVM> Blocked => Sort(Related.Where(user => _session.IsBlocked(user.Id)));

    /// <summary>
    /// The other users of the server. Until the server answers, the last answer is narrowed down by what is typed.
    /// </summary>
    public IReadOnlyList<PersonVM> Others => !NeedsServer
        ? []
        : Sort(_found.Where(user => !_session.IsContact(user.Id) && !_session.IsBlocked(user.Id)
            && user.Id != _session.GetCurrentUser().Id));

    private IEnumerable<UserModel> Related => _session.UserRelations.Select(relation => relation.User);

    /// <summary>Loads the users shown before anything is typed, where the server keeps no contacts.</summary>
    public Task LoadAsync() => NeedsServer ? SearchAsync() : Task.CompletedTask;

    /// <summary>The row of a user, the same one for as long as the finder lives.</summary>
    public PersonVM Get(UserModel user)
    {
        if (!_people.TryGetValue(user.Id, out var person))
            _people[user.Id] = person = new PersonVM(user, Relations);
        person.User = user;
        person.IsContact = _session.IsContact(user.Id);
        person.IsBlocked = _session.IsBlocked(user.Id);
        return person;
    }

    private IReadOnlyList<PersonVM> Sort(IEnumerable<UserModel> users)
    {
        var query = Query.Trim();
        return users.Where(user => Matches(user, query))
            .OrderBy(user => !NameOf(user).StartsWith(query, StringComparison.CurrentCultureIgnoreCase))
            .ThenBy(user => !IsOnline(user))
            .ThenBy(NameOf, StringComparer.CurrentCultureIgnoreCase)
            .Select(Get).ToList();
    }

    private static string NameOf(UserModel user) => user.DisplayName ?? user.Username;

    private static bool Matches(UserModel user, string query) =>
        NameOf(user).Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || user.Username.Contains(query, StringComparison.CurrentCultureIgnoreCase);

    public static bool IsOnline(UserModel user) => user.Status is not (UserStatus.Offline or UserStatus.Invisible);

    private void OnTypingPaused(object? sender, EventArgs e)
    {
        _typing.Stop();
        _ = SearchAsync();
    }

    private async Task SearchAsync()
    {
        var version = ++_searchVersion;
        var query = Query.Trim();
        IsSearching = true;
        var users = await _session.SearchUsers(query, SearchLimit);
        if (_isDisposed || version != _searchVersion)
            return;

        _found = users;
        IsSearching = false;
        Changed?.Invoke();
    }

    // Both are raised on the socket thread
    private void OnRelationsChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (!_isDisposed)
            Changed?.Invoke();
    });

    private void OnUserUpdated(UserModel user) => Dispatcher.UIThread.Post(() =>
    {
        if (_isDisposed || !_people.ContainsKey(user.Id))
            return;
        _found = _found.Select(found => found.Id == user.Id ? user : found).ToList();
        _people[user.Id].User = user;
        Changed?.Invoke();
    });

    public void Dispose()
    {
        _isDisposed = true;
        _typing.Stop();
        _typing.Tick -= OnTypingPaused;
        _session.UserRelationsChanged -= OnRelationsChanged;
        _session.UserUpdated -= OnUserUpdated;
    }
}
