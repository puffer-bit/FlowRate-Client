using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Application.Coordinator;
using Client.Application.Events;
using Client.Application.Ports.Repositories;
using Client.Application.Sessions.Hybrid;
using Client.Core.Coordinator;
using Client.Services;
using Client.ViewModels.Sessions.List;
using Microsoft.Extensions.Logging;
using ReactiveUI;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// Drawing on the shared screens of the session: who may draw on ours, where we may draw, and passing the lines on to
/// whoever shows them. UI thread.
/// </summary>
public sealed partial class HybridDrawingVM : ReactiveObject, IDisposable
{
    private readonly HybridSessionContext _context;
    private readonly ICoordinatorSession _coordinator;
    private readonly IHybridSession _session;
    private readonly HybridSessionConnection _connection;
    private readonly HybridPeersVM _peers;
    private readonly IScreenDrawingRepository _repository;
    private readonly ILogger? _logger;
    private readonly ScreenDrawingAccess _access;
    private readonly Dictionary<int, StreamDrawingVM> _screens = [];
    private readonly HashSet<int> _forbidden = [];
    private readonly IDisposable _peerListWatch;

    // The rows that offer to forbid drawing now
    private HybridSessionVM? _shownIn;

    public HybridDrawingVM(HybridSessionContext context, ICoordinatorSession coordinator, IHybridSession session,
        HybridSessionConnection connection, HybridPeersVM peers, IScreenDrawingRepository repository, ILogger? logger)
    {
        _context = context;
        _coordinator = coordinator;
        _session = session;
        _connection = connection;
        _peers = peers;
        _repository = repository;
        _logger = logger;
        _access = new ScreenDrawingAccess(context.Model.Id);

        ToggleCommand = ReactiveCommand.CreateFromTask(ToggleAsync);
        Own = For(context.CurrentUserId);
        _peerListWatch = peers.WatchProperty(nameof(HybridPeersVM.PeerList), part => part.PeerList).Subscribe(_ => ShowBans());

        // Comes many times a second, so past the bus
        coordinator.HybridSessionScreenDrawn += OnDrawn;
        Loading = LoadAsync();
    }

    /// <summary>Done once the remembered choice and bans are here. Never fails.</summary>
    public Task Loading { get; }

    /// <summary>
    /// The lines of the viewers can be shown over a monitor of this computer and stay out of what is shared. Set by
    /// whoever shows them; false where nobody does.
    /// </summary>
    public bool CanHostShow
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(IsSupported));
        }
    }

    /// <summary>It makes sense to ask the user whether the viewers may draw.</summary>
    public bool IsSupported => CanHostShow && _session.CanDrawOnScreens;

    /// <summary>What we share right now can be drawn on: a whole monitor, and it is known which one. Set as <see cref="CanHostShow"/>.</summary>
    public bool CanShow
    {
        get;
        set
        {
            if (field == value)
                return;

            this.RaiseAndSetIfChanged(ref field, value);
            _ = ApplyAsync();
        }
    }

    /// <summary>The user lets the viewers draw. Remembered for the next shares.</summary>
    public bool IsAllowed
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>Our own screen: what the viewers draw on it.</summary>
    public StreamDrawingVM Own { get; }

    /// <summary>Lets the viewers draw on our screen, or stops them.</summary>
    public ReactiveCommand<RxVoid, RxVoid> ToggleCommand { get; }

    private bool IsOpen => IsAllowed && CanShow && _session.CanDrawOnScreens;

    /// <summary>Drawing on the screen of one person, for as long as the session lasts.</summary>
    public StreamDrawingVM For(int userId)
    {
        if (_screens.TryGetValue(userId, out var known))
            return known;

        var isSelf = userId == _context.CurrentUserId;
        var screen = new StreamDrawingVM(_context.CurrentUserId, isSelf, part => _session.DrawOnScreen(userId, part),
            isSelf ? () => ToggleCommand.Execute().Subscribe() : null);
        _screens[userId] = screen;

        if (!isSelf)
            UpdateAccess(userId, screen);
        return screen;
    }

    public async Task SetAllowedAsync(bool isAllowed)
    {
        if (IsAllowed == isAllowed)
            return;

        IsAllowed = isAllowed;
        await ApplyAsync();
        await SaveAsync(() => _repository.SetCanViewersDrawAsync(isAllowed));
    }

    public void Dispose()
    {
        _coordinator.HybridSessionScreenDrawn -= OnDrawn;
        _peerListWatch.Dispose();
        _shownIn?.SetDrawingBans(null, null);
        _shownIn = null;

        foreach (var screen in _screens.Values)
            screen.Dispose();
    }

    private Task ToggleAsync() => SetAllowedAsync(!IsAllowed);

    private async Task LoadAsync()
    {
        try
        {
            var forbidden = await _repository.GetForbiddenAsync(_context.CoordinatorInstanceId, _context.CurrentUserId);
            var isAllowed = await _repository.CanViewersDrawAsync();
            _forbidden.UnionWith(forbidden);
            IsAllowed = isAllowed;
        }
        catch (Exception exception)
        {
            // Nobody draws rather than somebody who was forbidden to
            LogFailed(exception);
        }

        await ApplyAsync();
    }

    private async Task SetForbiddenAsync(int userId, bool isForbidden)
    {
        if (!(isForbidden ? _forbidden.Add(userId) : _forbidden.Remove(userId)))
            return;

        // At once, without waiting for the server
        if (isForbidden)
            Own.RemoveAuthor(userId);

        await ApplyAsync();
        await SaveAsync(() => _repository.SetForbiddenAsync(_context.CoordinatorInstanceId, _context.CurrentUserId, userId,
            isForbidden));
    }

    // Shows what is in effect now and tells the server
    private async Task ApplyAsync()
    {
        if (_context.IsClosed)
            return;

        Own.SetOwn(CanShow && _session.CanDrawOnScreens, IsOpen);
        ShowBans();

        // One that fails for a lost connection is sent again with the share
        var result = await _session.SetScreenDrawingAsync(IsOpen, _forbidden.ToArray());
        if (!result.IsSuccess)
            LogNotTold(result.ToString());
    }

    private async Task SaveAsync(Func<Task> save)
    {
        try
        {
            await save();
        }
        catch (Exception exception)
        {
            LogFailed(exception);
        }
    }

    // The menus of the members offer it only while there is something to draw on
    private void ShowBans()
    {
        var list = _peers.PeerList;
        if (_shownIn != list)
            _shownIn?.SetDrawingBans(null, null);

        _shownIn = list;
        if (IsOpen)
            list?.SetDrawingBans(_forbidden.ToHashSet(), (userId, isForbidden) => _ = SetForbiddenAsync(userId, isForbidden));
        else
            list?.SetDrawingBans(null, null);
    }

    private void UpdateAccess()
    {
        foreach (var (userId, screen) in _screens)
            if (screen != Own)
                UpdateAccess(userId, screen);
    }

    private void UpdateAccess(int userId, StreamDrawingVM screen)
    {
        screen.OwnName = _peers.ResolveDisplayedName(_context.CurrentUserId);
        screen.SetAccess(_access.IsAllowedBy(userId), _access.IsForbiddenBy(userId));
    }

    // Raised on the socket thread
    private void OnDrawn(ScreenDrawnEvent drawn)
    {
        if (drawn.SessionId == _context.Model.Id)
            Dispatcher.UIThread.Post(() => Show(drawn));
    }

    private void Show(ScreenDrawnEvent drawn)
    {
        // A line may still be on its way when we forbid its author to draw
        if (_context.IsClosed || !_screens.TryGetValue(drawn.SharerUserId, out var screen)
            || screen == Own && _forbidden.Contains(drawn.UserId))
            return;

        screen.Receive(drawn.UserId, _peers.ResolveDisplayedName(drawn.UserId), drawn.Part);
    }

    private void LogFailed(Exception exception) =>
        _logger?.LogError(exception, "Remembering who may draw on our screen failed.");

    private void LogNotTold(string reason) =>
        _logger?.LogWarning("The server was not told who may draw on our screen: {Reason}", reason);
}
