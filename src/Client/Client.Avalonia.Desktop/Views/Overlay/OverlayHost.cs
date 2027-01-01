using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Client.Application.Ports;
using Client.Application.Settings;
using Client.Avalonia.Controls.Drawing;
using Client.Core.Push;
using Client.Core.Settings;
using Client.Services;
using Client.Services.HotKeys;
using Client.Services.Overlay;
using Client.Services.Overlay.Linux;
using Client.ViewModels.Main;
using Client.ViewModels.Notifications;
using Client.ViewModels.Sessions.Hybrid;
using Client.ViewModels.Sessions.List;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Client.Views.Overlay;

/// <summary>
/// Keeps an overlay over the games while the user wants one and is in a session: opens it, moves it to another monitor
/// and closes it. The drawings of the viewers have their windows from here too, also when the user wants no overlay.
/// What goes wrong here turns off only the overlay. UI thread.
/// </summary>
internal sealed partial class OverlayHost : IDisposable
{
    private static readonly TimeSpan PlatformStopTime = TimeSpan.FromSeconds(2);

    private readonly Window _window;
    private readonly MainWindowVM _main;
    private readonly IOverlaySettingsService _settings;
    private readonly IHotKeysService _hotKeys;
    private readonly PersonNotices _notices;
    private readonly Action _showMainWindow;
    private readonly ILogger<OverlayHost> _logger;
    private readonly CompositeDisposable _subscriptions = [];
    private readonly SerialDisposable _sessionSubscriptions = new();

    private ActiveHybridSessionVM? _session;
    private IOverlayPlatform? _platform;
    private SessionOverlay? _overlay;
    private Target? _target;
    private bool _isStarting;
    private bool _isBroken;
    private bool _isDisposed;

    /// <param name="window">The main one: the monitors are known through it.</param>
    /// <param name="showMainWindow">Brings it up from wherever it is, the tray included.</param>
    public OverlayHost(Window window, MainWindowVM main, IOverlaySettingsService settings, IHotKeysService hotKeys,
        INotificationService notifications, Action showMainWindow, ILogger<OverlayHost> logger)
    {
        _window = window;
        _main = main;
        _settings = settings;
        _hotKeys = hotKeys;
        _notices = new PersonNotices(notifications);
        _showMainWindow = showMainWindow;
        _logger = logger;
    }

    // What the overlay stands on. A change of any part needs another one
    private sealed record Target(ActiveHybridSessionVM Session, ObservableCollection<PeerVM> Members, Screen Screen,
        bool IsOnlyForDrawings);

    public void Start()
    {
        _settings.SettingsChanged += OnSettingsChanged;
        _hotKeys.SettingsChanged += ApplySettings;
        _hotKeys.Triggered += OnHotKey;
        _main.ChatMessageReceived += OnMessageReceived;
        _window.Screens.Changed += OnScreensChanged;
        _subscriptions.Add(_main.WatchProperty(nameof(MainWindowVM.HybridSession), vm => vm.HybridSession).Subscribe(FollowSession));
        _subscriptions.Add(_main.WatchProperty(nameof(MainWindowVM.IsWindowActive), vm => vm.IsWindowActive).Subscribe(isActive =>
        {
            if (_overlay != null)
                _overlay.AreNoticesPaused = isActive;
        }));

        // The profile of a member and the chat with them open in the main window
        _subscriptions.Add(_main.UserCard.ViewProfileCommand.IsExecuting.Subscribe(LeaveForMainWindow));
        if (_main.SessionsList.OpenDirectChatCommand is { } openChat)
            _subscriptions.Add(openChat.IsExecuting.Subscribe(LeaveForMainWindow));
    }

    public void Dispose()
    {
        if (_isDisposed)
            return;

        _isDisposed = true;
        _settings.SettingsChanged -= OnSettingsChanged;
        _hotKeys.SettingsChanged -= ApplySettings;
        _hotKeys.Triggered -= OnHotKey;
        _main.ChatMessageReceived -= OnMessageReceived;
        _window.Screens.Changed -= OnScreensChanged;
        _subscriptions.Dispose();
        _sessionSubscriptions.Dispose();
        _notices.Dispose();
        Close();

        // Off the UI thread, which is on its way out: KWin keeps the script until it is told otherwise
        if (_platform is { } platform)
            Task.Run(async () => await platform.DisposeAsync()).Wait(PlatformStopTime);
    }

    private void FollowSession(ActiveHybridSessionVM? session)
    {
        // A lost connection ends the session on the thread it was noticed on
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => FollowSession(_main.HybridSession));
            return;
        }

        if (_isDisposed)
            return;

        _session = session;
        // Another session, another chance
        _isBroken = false;
        if (session != null)
            session.Drawing.CanHostShow = CanHostShowDrawings;

        _sessionSubscriptions.Disposable = session == null ? null : new CompositeDisposable
        {
            session.Drawing.WatchProperty(nameof(HybridDrawingVM.IsAllowed), part => part.IsAllowed).Skip(1).Subscribe(_ => Update()),
            ShowDrawings(session.Drawing.Own),
            // The list of the members comes a little later than the session
            session.Peers.WatchProperty(nameof(HybridPeersVM.PeerList), part => part.PeerList).Skip(1).Subscribe(_ => Update()),
            session.MyScreen.WatchProperty(nameof(HybridMyScreenVM.SharedInput), part => part.SharedInput).Skip(1).Subscribe(_ => Update())
        };
        Update();
    }

    private void Update()
    {
        if (_isDisposed)
            return;

        try
        {
            var target = FindTarget();

            if (target != _target)
            {
                Close();
                _target = target;
                if (target != null)
                    Open(target, _platform!);
            }

            ApplySettings();
        }
        catch (Exception exception)
        {
            LogFailed(exception);
            _isBroken = true;
            Close();
        }

        _hotKeys.SetActive(HotKeyAction.ToggleOverlay, _target is { IsOnlyForDrawings: false });
        UpdateDrawing();
    }

    private void OnSettingsChanged()
    {
        // Turned off and on again, it gets another chance
        if (!_settings.Current.IsEnabled)
            _isBroken = false;

        Update();
    }

    private bool CanHostShowDrawings => OverlayPlatform.MayShowDrawings && !_isBroken && _platform is null or { CanHideFromCapture: true };

    // Tells the session whether the viewers can draw on what it shares
    private void UpdateDrawing()
    {
        if (_session is not { } session)
            return;

        var drawing = session.Drawing;
        drawing.CanHostShow = CanHostShowDrawings;
        drawing.CanShow = drawing.CanHostShow && FindSharedScreen(session.MyScreen.SharedInput) != null;
    }

    // The lines come from the session, and go to whatever overlay there is at the moment
    private IDisposable ShowDrawings(StreamDrawingVM own)
    {
        void Show(StrokePart part, bool isOwn) => _overlay?.Draw(drawings => drawings.Show(part, isOwn));
        void RemoveAuthor(int userId) => _overlay?.RemoveDrawingsOf(userId);
        void Clear() => _overlay?.ClearDrawings();

        own.Drawn += Show;
        own.AuthorRemoved += RemoveAuthor;
        own.Cleared += Clear;
        return Disposable.Create(() =>
        {
            own.Drawn -= Show;
            own.AuthorRemoved -= RemoveAuthor;
            own.Cleared -= Clear;
        });
    }

    private Target? FindTarget()
    {
        if (_isBroken || _session is not { Peers.PeerList.Peers: { } members } session)
            return null;

        var sharedScreen = FindSharedScreen(session.MyScreen.SharedInput);
        var isForDrawings = OverlayPlatform.MayShowDrawings && session.Drawing is { IsSupported: true, IsAllowed: true }
                            && sharedScreen != null;
        if (!_settings.Current.IsEnabled && !isForDrawings)
            return null;

        if (_platform == null)
        {
            if (!_isStarting)
                _ = StartPlatformAsync();
            return null;
        }

        // An overlay in the stream is worse than none
        if (!_platform.CanHideFromCapture && session.MyScreen.SharedInput != null)
            return null;

        // The game is most likely on the monitor that is shared, and without a share on the main one
        var screen = sharedScreen ?? _window.Screens.Primary ?? _window.Screens.All.FirstOrDefault();
        return screen == null ? null : new Target(session, members, screen, !_settings.Current.IsEnabled);
    }

    private async Task StartPlatformAsync()
    {
        _isStarting = true;
        IOverlayPlatform? platform = null;

        try
        {
            platform = await OverlayPlatform.StartAsync(_logger);
        }
        catch (Exception exception)
        {
            LogFailed(exception);
        }

        _isStarting = false;
        _isBroken = platform == null;
        _platform = platform;

        if (!_isDisposed)
            Update();
        else if (platform != null)
            await platform.DisposeAsync();
    }

    /// <returns>Null without a share, when a window is shared and when it cannot be told which monitor it is.</returns>
    private Screen? FindSharedScreen(VideoInput? shared)
    {
        var screens = _window.Screens.All;
        return shared switch
        {
            PipeWireVideoInput input => PortalMonitor.Find(input, screens.Select(screen => screen.Bounds).ToList()) is { } index
                ? screens[index] : null,
            MonitorVideoInput input => screens.FirstOrDefault(screen => screen.TryGetPlatformHandle()?.Handle == input.Handle),
            _ => null
        };
    }

    private void Open(Target target, IOverlayPlatform platform)
    {
        var (session, members, screen, _) = target;
        _overlay = new SessionOverlay(screen, new OverlaySession(members, session.StatusBar, _notices.Items,
            [session.ShowMessageBox, _main.ShowMessageBox], session.SelectSources), CreateLook(), platform, _logger)
        {
            AreNoticesPaused = _main.IsWindowActive
        };
        _overlay.ScaleChanged += scale => _ = SaveScaleAsync(scale);
    }

    private void Close()
    {
        _overlay?.Dispose();
        _overlay = null;
        _target = null;
    }

    private void ApplySettings()
    {
        // With only the drawings of the viewers there is nothing to set up
        if (_overlay is not { } overlay || _target is not { IsOnlyForDrawings: false })
            return;

        var look = CreateLook();
        if (overlay.Look != look)
            overlay.Look = look;

        if (_settings.Current.ShowsMembers)
            _ = overlay.ShowMembersAsync();
        else
            overlay.HideMembers();

        if (_settings.Current.ShowsNotifications)
            overlay.ShowNotices();
        else
            overlay.HideNotices();
    }

    private OverlayLook CreateLook() => new(_settings.Current.MembersCorner, _settings.Current.NotificationsCorner,
        _settings.Current.Scale, HotKeyGesture.TextOf(_hotKeys.Current, HotKeyAction.ToggleOverlay));

    private async Task SaveScaleAsync(double scale)
    {
        try
        {
            await _settings.SaveSettingsAsync(_settings.Current with { Scale = scale });
        }
        catch (Exception exception)
        {
            LogSaveFailed(exception);
        }
    }

    private void OnHotKey(HotKeyAction action)
    {
        // The default keys type a character: in the text of a message they are only that
        if (action != HotKeyAction.ToggleOverlay || _overlay is not { } overlay || _target is not { IsOnlyForDrawings: false }
            || (_window.IsActive && _window.FocusManager?.GetFocusedElement() is TextBox))
            return;

        _ = ToggleInteractiveAsync(overlay);
    }

    private async Task ToggleInteractiveAsync(SessionOverlay overlay)
    {
        try
        {
            await overlay.ToggleInteractiveAsync();
        }
        catch (Exception exception)
        {
            LogFailed(exception);
        }
    }

    private void LeaveForMainWindow(bool isOpening)
    {
        if (!isOpening || _overlay is not { IsInteractiveOpen: true } overlay)
            return;

        overlay.CloseInteractive();
        _showMainWindow();
    }

    // In the main window the messages are seen without the overlay
    private void OnMessageReceived(PushPayload message)
    {
        if (_overlay != null && _settings.Current is { IsEnabled: true, ShowsNotifications: true } && !_main.IsWindowActive)
            _notices.AddMessage(message);
    }

    // The monitor may be gone or moved, even when it is the same object
    private void OnScreensChanged(object? sender, EventArgs e)
    {
        Close();
        Update();
    }

    [LoggerMessage(LogLevel.Error, "The overlay failed")]
    private partial void LogFailed(Exception exception);

    [LoggerMessage(LogLevel.Warning, "Could not save the size of the overlay")]
    private partial void LogSaveFailed(Exception exception);
}
