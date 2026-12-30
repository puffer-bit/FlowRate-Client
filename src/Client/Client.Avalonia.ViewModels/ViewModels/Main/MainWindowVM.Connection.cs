using System;
using System.Linq;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Application.Coordinator;
using Client.Application.Tasks;
using Client.Avalonia.Localization;
using Client.Core.Coordinator;
using Client.Core.Sessions.Hybrid;
using Client.Core.Settings;
using Client.Core.Users;
using Client.Services;
using Client.ViewModels.Connections;
using Client.ViewModels.Dialogs;
using Client.ViewModels.Sessions;
using Client.ViewModels.Sessions.Chat;
using Client.ViewModels.Sessions.Hybrid;
using Client.ViewModels.Sessions.List;
using Microsoft.Extensions.Logging;

namespace Client.ViewModels.Main;

public sealed partial class MainWindowVM
{
    private ICoordinatorSession? _coordinatorSession;
    private CancellationTokenSource _connectionCancellationSource = new();
    private readonly EventSubscriptions _coordinatorSubscriptions = new();

    // Counts the loads of the coordinator data; a load outlived by a loss or a disconnect stops at its next step
    private int _restoreId;

    // Closed while the application is off the screen: neither the loss nor the return is played
    private bool _isConnectionSuspended;

    // Lost inside a hybrid session: the reconnect joins it again, and its join sound tells of both
    private bool _isRejoinExpected;
    private bool _isConnectedSoundDeferred;

    // The voice went on through the loss, so neither the loss nor the return is played over it
    private bool _isVoiceKept;

    // The user left the voice while the connection was away: it is not returned to
    private bool _isVoiceLeftOffline;

    private Task SetStatus(string key, bool isActive) => StatusLine.SetAsync(() => Strings.Get(key), isActive);

    // The connection being made or restored, in the task list, while the status line tells of it
    private ITrackedTask? _connectionTask;

    /// <summary>
    /// Every step of a connection goes through the status line: while it says an action goes on, one task
    /// follows it with the same text, from the first attempt to the connection or its end. Called on the UI thread.
    /// </summary>
    private void OnStatusChanged(string text, bool isActive)
    {
        if (isActive)
        {
            if (_connectionTask is { State: TrackedTaskState.Running } running)
                running.SetTitle(text);
            else
                _connectionTask = _taskTracker.Begin(TrackedTaskKind.Connection, TrackedTaskStage.Connecting, text);
            return;
        }

        if (_connectionTask is not { } task)
            return;
        _connectionTask = null;

        if (IsConnected)
            task.Complete();
        else if (text == Strings.Get("main.status.connectionFailed"))
            task.Fail(text);
        // Skipped, left or given up: the message box or the user tells about it already
        else
            task.Dispose();
    }

    /// <param name="skipped">
    /// Cancelled when the user skips the connection at start: whatever is left of it is given up without a word.
    /// </param>
    private async Task AutoConnectToCoordinator(SavedCoordinatorModel coordinator, SavedUserModel user,
        CancellationToken skipped = default)
    {
        var result = await _autoConnect.ConnectAsync(coordinator, user, skipped);
        switch (result.Outcome)
        {
            // An account without a device here, or whose device ended, logs in again: the connect window opens on it
            case AutoConnectOutcome.NeedsLogin:
                await RevealStartupAsync();
                await ConnectToCoordinator((coordinator.CoordinatorId, user.Id));
                break;
            case AutoConnectOutcome.Connected:
                _coordinatorSession = result.Session;
                await FinalizeCoordinatorConnection();
                break;
        }
    }

    private Task ConnectToCoordinator() => ConnectToCoordinator(null);

    /// <param name="account">The saved account the connect window opens on, instead of the server connected to last.</param>
    /// <param name="prepare">Fills the connect window in before it is shown, as a link does.</param>
    private async Task ConnectToCoordinator((string CoordinatorId, int UserId)? account,
        Action<ConnectWindowVM>? prepare = null)
    {
        if (_coordinatorSession != null &&
            _coordinatorSession.ConnectionStatus != CoordinatorState.Connected)
        {
            await _connectionCancellationSource.CancelAsync();
            // Left as a disconnect leaves it: the list kept for the reconnect must not stay once it is given up
            await DisconnectFromCoordinator(isQuiet: true);
            _coordinatorSession.Dispose();
            _coordinatorSession = null;
            _connectionCancellationSource = new();
        }

        var connectWindow = _createConnectWindow();
        if (account is var (coordinatorId, userId))
            connectWindow.PreferAccount(coordinatorId, userId);
        // Only a connected server is left by a new connect: one still connecting was dropped above, and one the user is
        // disconnecting from is left anyway
        if (_coordinatorSession is { ConnectionStatus: CoordinatorState.Connected } connected && connected != _disconnecting)
            connectWindow.WarnAboutLeavingConnectedServer();
        prepare?.Invoke(connectWindow);
        var newCoordinator = await ShowConnectWindow.Handle(connectWindow);
        if (newCoordinator is { ConnectionStatus: CoordinatorState.Connected })
        {
            // The server connected so far is left only now, once the new one is there: a cancelled connect keeps it.
            // Left as a disconnect leaves it, so its hybrid session, media and subscriptions do not outlive it
            if (_coordinatorSession is { } previous && previous != newCoordinator)
            {
                await DisconnectFromCoordinator(isQuiet: true);
                previous.Dispose();
            }

            _coordinatorSession = newCoordinator;
            await FinalizeCoordinatorConnection();
        }
    }

    /// <summary>
    /// Closes the socket of the server as the application exits, so that the server takes the user out of the
    /// calls at once instead of after the heartbeat times out. The server is still the one to restore at the
    /// next start. Waits no longer than <paramref name="timeout"/>, called from the UI thread.
    /// </summary>
    public void DisconnectOnExit(TimeSpan timeout)
    {
        if (_coordinatorSession is not { } session)
            return;

        try
        {
            // Off the UI thread, which is blocked here: nothing of the close may wait for it
            Task.Run(session.Disconnect).Wait(timeout);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "The server could not be disconnected on exit");
        }
    }

    // The server the user is disconnecting from: it stays connected until its socket is closed, and a connect window
    // opened meanwhile must not warn about leaving it
    private ICoordinatorSession? _disconnecting;

    // Asked for by the user: the server left on purpose must not notify this device any more
    private async Task Disconnect()
    {
        var session = _coordinatorSession;
        _disconnecting = session;
        try
        {
            if (session != null)
                await _pushRegistration.UnregisterAsync(session);

            await DisconnectFromCoordinator();
            await SetStatus("main.status.offline", false);
            session?.Dispose();

            // A connect may have replaced it meanwhile
            if (_coordinatorSession == session)
                _coordinatorSession = null;
        }
        finally
        {
            if (_disconnecting == session)
                _disconnecting = null;
        }
    }

    private async Task FinalizeCoordinatorConnection()
    {
        _deviceEnded = false;
        var session = _coordinatorSession!;
        LoginPromptVM.Attach(session, AskLogin);
        _coordinatorSubscriptions
            // Calls in chats are hybrid sessions too
            .Add(() => _autoIdle?.Attach(session, () => OpenedSessions?.IsInHybridSession == true),
                () => _autoIdle?.Detach())
            .Add(() => session.ChatCallFailed += OnChatCallFailed, () => session.ChatCallFailed -= OnChatCallFailed)
            .Add(() => session.ChatCallChanged += OnChatCallChanged,
                () => { session.ChatCallChanged -= OnChatCallChanged; DismissCallToast(); })
            .Add(() => session.StateChanged += OnConnectionStateChanged, () => session.StateChanged -= OnConnectionStateChanged)
            .Add(() => session.ReconnectScheduled += OnReconnectScheduled, () => session.ReconnectScheduled -= OnReconnectScheduled)
            .Add(() => session.DeviceEnded += OnDeviceEnded, () => session.DeviceEnded -= OnDeviceEnded)
            .Add(() => session.PermissionsChanged += OnPermissionsChanged, () => session.PermissionsChanged -= OnPermissionsChanged)
            .Add(() => session.CurrentUserChanged += OnCurrentUserChanged, () => session.CurrentUserChanged -= OnCurrentUserChanged)
            .Add(() => session.ServerRoundTripChanged += OnServerRoundTripChanged,
                () => session.ServerRoundTripChanged -= OnServerRoundTripChanged)
            .Add(() => session.TextMessageAdded += _pushReporter.OnTextMessageAdded,
                () => session.TextMessageAdded -= _pushReporter.OnTextMessageAdded)
            .Add(() => _avatars.Attach(session), () => _avatars.Attach(null))
            .Add(() => ServerRoundTrip = session.ServerRoundTrip, () => ServerRoundTrip = null);
        _serverNotices.Attach(_coordinatorSubscriptions, session);

        // A connect the user asked for starts from nothing, whatever an earlier run has left
        _lastSession.Forget(session.CoordinatorModel?.Id);

        await RestoreCoordinatorData();
        Dispatcher.UIThread.Post(() => _ = PromptRecoveryPhraseAsync());
    }

    private void UnsubscribeFromCoordinator() => _coordinatorSubscriptions.Clear();

    /// <summary>The saved account of the session: its server and user, unless the device is temporary.</summary>
    private (string CoordinatorId, int UserId)? SavedAccountOf(ICoordinatorSession? session)
    {
        if (session is not { CoordinatorModel.Id: var coordinatorId } || session.IsTemporaryDevice)
            return null;
        try
        {
            return (coordinatorId, session.GetCurrentUser().Id);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private AccountSecurityHooks CreateSecurityHooks() => new(
        async phrase =>
        {
            if (SavedAccountOf(_coordinatorSession) is (string coordinatorId, int userId))
                await _accounting.KeepRecoveryPhraseAsync(coordinatorId, userId, phrase);
        },
        async keep =>
        {
            if (SavedAccountOf(_coordinatorSession) is (string coordinatorId, int userId))
                await _accounting.ConfirmRecoveryPhraseSavedAsync(coordinatorId, userId, keep);
        },
        async () => SavedAccountOf(_coordinatorSession) is (string coordinatorId, int userId)
            ? await _accounting.GetRecoveryPhraseAsync(coordinatorId, userId)
            : null,
        async () =>
        {
            if (SavedAccountOf(_coordinatorSession) is (string coordinatorId, int userId))
                await _accounting.ForgetDeviceAsync(coordinatorId, userId, LoginLostReason.LoggedOut);
            Dispatcher.UIThread.Post(() => _ = Disconnect());
        });

    /// <summary>
    /// Asks the user to save the recovery phrase of the account while it waits on this device: after the account was
    /// registered or moved over, at each start until it is saved.
    /// </summary>
    private async Task PromptRecoveryPhraseAsync()
    {
        if (SavedAccountOf(_coordinatorSession) is not (string coordinatorId, int userId))
            return;

        try
        {
            var saved = (await _accounting.GetAllSavedCoordinatorsAsync())
                .SelectMany(coordinator => coordinator.Users)
                .FirstOrDefault(user => user.CoordinatorId == coordinatorId && user.Id == userId);
            if (saved is not { IsRecoveryPhraseSaved: false, RecoveryPhrase: { } phrase })
                return;

            var box = new MessageBoxVM(Icon.KeyWarning, Buttons.OkCancel, Strings.Get("recoveryPhrase.save.text"),
                Strings.Get("recoveryPhrase.save.title"))
            {
                Detail = Profile.AccountSecurityVM.NumberWords(phrase),
                CopyText = phrase,
                CheckBoxText = Strings.Get("recoveryPhrase.keepOnDevice")
            };
            if (await ShowMessageBox.Handle(box) == Result.Ok)
                await _accounting.ConfirmRecoveryPhraseSavedAsync(coordinatorId, userId, box.IsChecked);
        }
        catch (Exception exception)
        {
            LogSuccessfulConnectionSaveFailed(exception, coordinatorId);
        }
    }

    private async Task RestoreCoordinatorData()
    {
        if (_coordinatorSession is not { } session)
            return;

        var restoreId = ++_restoreId;

        // A connection back after the application was off the screen is no news to tell
        _isConnectedSoundDeferred = false;
        if (!IsConnected && !_isConnectionSuspended && !_isVoiceKept)
        {
            if (_isRejoinExpected && _lastSession.IsKept && !Client.Tools.AppInfo.LaunchOptions.Current.PreventAutoConnect)
                _isConnectedSoundDeferred = true;
            else
                _sounds?.Play(Client.Application.Sounds.SoundEvent.Connected);
        }
        _isConnectionSuspended = false;
        _isVoiceKept = false;
        _isRejoinExpected = false;
        IsConnected = true;
        ConnectionInfo.Attach(session.ConnectedAddress, session.IsCertificateVerified);
        User = session.GetCurrentUser();
        Access.Update(session.Permissions);
        _avatars.Attach(session);
        UserCard.AttachUser(User);

        // Connected already: the loading of the sessions is a task with no share to tell, not a state of the connection
        await SetStatus("main.status.connected", false);
        if (!IsRestoreCurrent(session, restoreId))
            return;

        SessionsList.ShowLoading();
        if (!IsRestoreCurrent(session, restoreId))
            return;

        // Ends as canceled when the connection goes away during the load
        using var task = _taskTracker.Begin(TrackedTaskKind.Loading, TrackedTaskStage.Loading,
            Strings.Get("tasks.sessions"), session.GetCoordinatorName());
        await AttachSessionManager(session, restoreId, task);
    }

    // The connection may be lost or closed at any await of a load: what comes after is somebody else's
    private bool IsRestoreCurrent(ICoordinatorSession session, int restoreId) =>
        restoreId == _restoreId && _coordinatorSession == session && session.ConnectionStatus == CoordinatorState.Connected;

    /// <summary>
    /// Saves what is on screen and the hybrid session we are in, to return there once a lost
    /// connection is restored.
    /// </summary>
    private void RememberLastSession()
    {
        if (!IsConnected
            || _coordinatorSession is not { ConnectionStatus: CoordinatorState.Connected, CoordinatorModel.Id: var coordinatorId })
            return;

        _lastSession.Remember(coordinatorId, new LastSession((CurrentContent as ActiveChatSessionVM)?.Id,
            CurrentContent is ActiveHybridSessionVM, OpenedSessions?.HybridSession?.Model.Id));
    }

    /// <summary>
    /// Enters the sessions the lost connection has taken us out of: joins the hybrid session again
    /// and shows what was on screen. A screen that was shared is not shared again.
    /// </summary>
    private async Task RestoreLastSessionAsync()
    {
        if (Client.Tools.AppInfo.LaunchOptions.Current.PreventAutoConnect)
        {
            _lastSession.IsKept = false;
            return;
        }
        if (!_lastSession.IsKept)
            return;

        var coordinatorSession = _coordinatorSession;
        var last = coordinatorSession?.CoordinatorModel?.Id is { } coordinatorId
            ? await _lastSession.ReadAsync(coordinatorId)
            : null;

        // Lost again or left while the database answered
        if (!_lastSession.IsKept || coordinatorSession != _coordinatorSession || OpenedSessions is not { } sessions
            || coordinatorSession?.ConnectionStatus != CoordinatorState.Connected)
            return;

        _lastSession.IsKept = false;

        if (last != null)
        {
            var hybrid = last.HybridSessionId is { } hybridId && !_isVoiceLeftOffline
                ? SessionsList.Sessions.FirstOrDefault(item => item is HybridSessionVM && item.Model.Id == hybridId)
                : null;
            var joined = hybrid != null ? sessions.Open(hybrid.Model) : null;

            // Joined again, or never left: its join sound tells of the connection too
            if (joined != null)
                _isConnectedSoundDeferred = false;

            // An opened chat stays on screen through the reconnect, and the user may have opened another meanwhile
            if (CurrentContent == null)
            {
                if (last.IsHybridSessionShown && joined != null)
                    ChangeContent(joined);
                else if (last.ShownChatId is { } chatId)
                    TryShowChat(coordinatorSession.CoordinatorModel!.Id, chatId);
            }
        }

        // No session to join again, e.g. it is gone by now: the connection tells of itself after all
        PlayDeferredConnectedSound();

        // The sessions that are gone by now are not returned to after the next loss
        RememberLastSession();
    }

    private void PlayDeferredConnectedSound()
    {
        if (!_isConnectedSoundDeferred)
            return;

        _isConnectedSoundDeferred = false;
        _sounds?.Play(Client.Application.Sounds.SoundEvent.Connected);
    }

    // Raised on the transport thread
    private void OnServerRoundTripChanged(TimeSpan? roundTrip) =>
        Dispatcher.UIThread.Post(() => ServerRoundTrip = roundTrip);

    // Raised on socket and thread pool threads
    private void OnCurrentUserChanged(UserModel user) => Dispatcher.UIThread.Post(() =>
    {
        User = user;
        UserCard.AttachUser(user);
    });

    // Raised on the transport thread
    private void OnPermissionsChanged(CoordinatorPermissions permissions) =>
        Dispatcher.UIThread.Post(() => Access.Update(permissions));

    // Raised on any thread; the session dropped the key, and the saved account needs a login
    private volatile bool _deviceEnded;

    private void OnDeviceEnded(Shared.Enums.Auth.DeviceEndReason? reason)
    {
        _deviceEnded = true;
        _serverNotices.TellDeviceEnded(reason);
    }

    /// <summary>
    /// The coordinator session reconnects on its own. The hybrid session goes on meanwhile where the server keeps
    /// our place in it, and is closed elsewhere; opened chats stay and catch up once the connection returns.
    /// </summary>
    /// <param name="isSuspended">Closed on purpose while the application is off the screen, which is no news to tell.</param>
    private void OnConnectionLost(bool isSuspended)
    {
        var wasInHybridSession = OpenedSessions?.HybridSession != null;

        // Before anything is closed here: what is remembered is where the user was, not this
        _lastSession.IsKept = true;
        _restoreId++;
        _isConnectionSuspended = isSuspended;
        _isVoiceKept = !isSuspended && OpenedSessions?.HybridSession is { OutlivesConnection: true };
        _isRejoinExpected = wasInHybridSession && !isSuspended && !_isVoiceKept;
        _isConnectedSoundDeferred = false;

        if (CurrentContent is not ActiveChatSessionVM && !(_isVoiceKept && CurrentContent is ActiveHybridSessionVM))
            ChangeContent(null);
        if (!_isVoiceKept)
            OpenedSessions?.LeaveHybridSession(isQuiet: true);
        _isVoiceLeftOffline = false;
        ServerTitle.DetachCoordinator();
        SessionsList.ShowReconnecting();
        DetachUser(isQuiet: isSuspended || _isVoiceKept);

        if (!isSuspended)
            _ = SetStatus(_isVoiceKept ? "main.status.connectionLostVoiceKept"
                : wasInHybridSession ? "main.status.connectionLostVoiceClosed"
                : "main.status.connectionLost", true);
    }

    private void OnReconnectScheduled(int attempt, TimeSpan delay)
    {
        // The first attempt follows at once, the lost connection message stays for it
        if (attempt == 1)
            return;

        _ = StatusLine.SetAsync(() => Strings.Format("main.status.reconnectAttempt", ("attempt", attempt)), true);
    }

    /// <param name="isQuiet">Left without the disconnected sound: the connection closed on purpose or is replaced at once.</param>
    private void DetachUser(bool isQuiet = false)
    {
        // Only a connection that was there is lost: a reconnect giving up later is not a second one
        if (IsConnected && !isQuiet)
            _sounds?.Play(Client.Application.Sounds.SoundEvent.Disconnected);
        IsConnected = false;
        ConnectionInfo.Detach();
        User = null;
        UserCard.DetachUser();
    }

    /// <param name="isQuiet">Left for another server: its connected sound is enough.</param>
    private async Task DisconnectFromCoordinator(string? disconnectMessage = null, Icon messageIcon = Icon.Info,
        bool isQuiet = false)
    {
        // Already left, e.g. by the user while a failed load was still telling about it
        if (_coordinatorSession is not { } session)
            return;

        _restoreId++;
        UnsubscribeFromCoordinator();
        ChangeContent(null);
        DetachSessionManager();

        // Left for good, by the user or by an end no reconnect follows: there is nowhere to return to
        _lastSession.Forget(session.CoordinatorModel?.Id);

        // Before the socket is closed: until then the menu would still offer to disconnect
        DetachUser(isQuiet);
        await session.Disconnect();
        await SetStatus("main.status.offline", false);
        if (!string.IsNullOrEmpty(disconnectMessage))
            Dispatcher.UIThread.Post(async () =>
            {
                await ShowMessageBox.Handle(new MessageBoxVM(messageIcon,
                    Buttons.Ok, Strings.Format("main.disconnected.message", ("reason", disconnectMessage)),
                    Strings.Get("main.disconnected.title")));
            });
    }

    private async Task AttachSessionManager(ICoordinatorSession session, int restoreId, ITrackedTask task)
    {
        try
        {
            await SessionsList.AttachCoordinator(session);
            if (!IsRestoreCurrent(session, restoreId))
                return;
            // Not awaited: the checks of the opened chats change once the positions of the others come
            _ = _chatServices.Receipts?.AttachAsync(session);

            await ServerTitle.AttachCoordinator(session);
            _serverNotices.NotifyServerUpdate(session);
            AttachOpenedSessions(session);
            AttachKeptVoice();
            if (session.CurrentCall == null)
                await RestoreLastSessionAsync();
            // A push action may complete while the initial session list is still loading; rings shown then
            // waited for the chats to be named
            foreach (var call in session.ChatCalls.Values)
                OnChatCallChanged(call);
            if (IsRestoreCurrent(session, restoreId))
                task.Complete();
        }
        catch (Exception e)
        {
            // Failed because the connection went away: the reconnect or the disconnect that follows tells about it
            if (!IsRestoreCurrent(session, restoreId))
            {
                LogSessionsLoadInterrupted(e, session.GetCoordinatorName());
                return;
            }

            LogSessionsInfoFailed(e, session.GetCoordinatorName());
            task.Fail(Strings.Get("main.sessionsInfoFailed"));
            await ShowMessageBox.Handle(new MessageBoxVM(Icon.Fatal, Buttons.Ok,
                Strings.Get("main.sessionsInfoFailed"), Strings.Get("common.error")));

            // The user may have disconnected while the message was open
            if (IsRestoreCurrent(session, restoreId))
                await DisconnectFromCoordinator();
        }
    }

    /// <summary>Joins the voice that went on through a lost connection with the list, which was loaded anew.</summary>
    private void AttachKeptVoice()
    {
        if (OpenedSessions?.HybridSession is not { } kept
            || SessionsList.State != Client.ViewModels.Sessions.List.SessionsListState.Loaded)
            return;

        // A call is not in the list: it runs under its chat. Whether it still does is told by the call itself
        if (kept.Model.CallId != null)
        {
            if (SessionsList.FindChat(kept.Model.Id) == null)
                OpenedSessions.LeaveHybridSession();
            else
                _ = AttachCallSessionAsync(kept);
            return;
        }

        // Deleted meanwhile, or closed to us
        if (SessionsList.FindHybridSession(kept.Model.Id)?.Model is not HybridSessionModel model)
        {
            OpenedSessions.LeaveHybridSession();
            return;
        }

        kept.UpdateModel(model);
        _ = AttachCallSessionAsync(kept);
    }

    private void DetachSessionManager()
    {
        DetachOpenedSessions();
        SessionsList.DetachCoordinator();
        _chatServices.Receipts?.Detach();
        ServerTitle.DetachCoordinator();
    }

    private void AttachOpenedSessions(ICoordinatorSession session)
    {
        // Kept through a reconnect: the same coordinator session is connected again
        if (OpenedSessions == null)
        {
            var sessions = new OpenedSessions(session, _chatServices, ChatReads, CreateHybridSession,
                _users.ViewProfileCommand, _users.BanUserCommand, _users.UnbanUserCommand, _users.OpenDirectChatCommand);
            sessions.RemoveFromGroup = SessionsList.RemoveFromGroupAsync;
            sessions.ShowCallSession = ShowCallSession;
            SessionsList.ShowCallSession = ShowCallSession;
            sessions.SessionClosed += OnSessionClosed;
            sessions.HybridSessionChanged += OnHybridSessionChanged;
            sessions.HybridSessionMovedOut += OnHybridSessionMovedOut;
            OpenedSessions = sessions;
        }

        // Messages left from the last run go without their chat being opened
        _chatServices.Outbox?.Attach(session);

        // On the first connect nothing is open yet, but chats cached by an earlier run may be gone
        RestoreOpenedChats(OpenedSessions);
    }

    private void RestoreOpenedChats(OpenedSessions sessions)
    {
        if (SessionsList.State != Client.ViewModels.Sessions.List.SessionsListState.Loaded)
            return;

        sessions.CloseChatsExcept(SessionsList.Sessions
            .Where(session => session is not HybridSessionVM)
            .Select(session => session.Model.Id)
            .ToHashSet());

        // The list was loaded anew and does not know which of its sessions is on screen
        if (CurrentContent is ActiveChatSessionVM chat)
            SessionsList.SetShownSession(chat.Id, false);
    }

    private void DetachOpenedSessions()
    {
        var sessions = OpenedSessions;
        if (sessions == null)
            return;

        OpenedSessions = null;
        // Disposed while still subscribed, so the sessions list learns that we left the hybrid session
        sessions.Dispose();
        sessions.SessionClosed -= OnSessionClosed;
        sessions.HybridSessionChanged -= OnHybridSessionChanged;
        sessions.HybridSessionMovedOut -= OnHybridSessionMovedOut;
    }

    /// <summary>
    /// Tells the connection that the application left the screen: after a short while it closes, so
    /// that the server counts the user as away and notifies the device instead. A hybrid session
    /// keeps the connection: its media would not survive.
    /// </summary>
    public Task SuspendConnection() =>
        _coordinatorSession == null || OpenedSessions?.IsInHybridSession == true
            || _coordinatorSession.CurrentCall != null
            ? Task.CompletedTask
            : _coordinatorSession.Suspend();

    /// <summary>
    /// Tells the connection that the application is back, which restores it if it was closed.
    /// </summary>
    public Task ResumeConnection() => _coordinatorSession?.Resume() ?? Task.CompletedTask;

    // Raised on socket and thread pool threads
    private void OnConnectionStateChanged(CoordinatorState status)
    {
        if (status != CoordinatorState.Connected) Dispatcher.UIThread.Post(DismissCallToast);
        switch (status)
        {
            case CoordinatorState.Connecting:
                _ = SetStatus("main.status.waitingForServer", true);
                return;
            // Only a reconnect that stopped on an unexpected error reports it here
            case CoordinatorState.Failed:
                PostDisconnect(Strings.Get("main.reconnect.failed"));
                return;
            // Only a reconnect reports it here, after the server rejected the credentials
            case CoordinatorState.OnlineLimitReached:
                PostDisconnect(Strings.Get("connect.failed.onlineLimitReached"));
                return;
            case CoordinatorState.UserLimitReached:
                PostDisconnect(Strings.Get("connect.failed.userLimitReached"));
                return;
            case CoordinatorState.AuthenticationFailed:
                PostDisconnect(Strings.Get("main.reconnect.loginRejected"));
                return;
            // Only a reconnect reports it here: the user gave up the password or code it asked for
            case CoordinatorState.AuthenticationNeeded:
                PostDisconnect(Strings.Get("main.reconnect.loginGivenUp"));
                return;
            case CoordinatorState.PasskeyRequired:
                PostDisconnect(Strings.Get("main.reconnect.passkeyRequired"));
                return;
            // A reconnect ends with it, e.g. the account was deleted: told by OnDeviceEnded, left here
            case CoordinatorState.DeviceEnded:
                Dispatcher.UIThread.Post(() => _ = DisconnectFromCoordinator());
                return;
            // Only a reconnect reports it here: banned while online, the user is disconnected and comes back
            case CoordinatorState.Denied:
                PostDisconnect(Strings.Get("main.reconnect.banned") + (string.IsNullOrWhiteSpace(_coordinatorSession?.BanReason) ? "" : "\n" + _coordinatorSession.BanReason));
                return;
            // Only a reconnect reports it here: the server was updated or rolled back while the user was online
            case CoordinatorState.ClientOutdated:
                PostDisconnect(Strings.Get("main.reconnect.clientOutdated"));
                return;
            case CoordinatorState.ServerOutdated:
                PostDisconnect(Strings.Get("main.reconnect.serverOutdated"));
                return;
            // Only a reconnect reports it here
            case CoordinatorState.CoordinatorMismatch:
                PostDisconnect(CertificateTrustMessages.GetCoordinatorMismatch(_coordinatorSession?.CoordinatorMismatch),
                    Icon.KeyWarning);
                return;
            // Only a reconnect reports it here; trusting a new certificate needs the connect window
            case CoordinatorState.CertificateNotTrusted:
                PostDisconnect(CertificateTrustMessages.GetReconnectStopped(_coordinatorSession?.UntrustedCertificate),
                    Icon.KeyWarning);
                return;
            case CoordinatorState.Disconnected:
                if (_deviceEnded)
                {
                    Dispatcher.UIThread.Post(() => _ = DisconnectFromCoordinator());
                    return;
                }
                PostDisconnect(Strings.Get("main.serverShutDown"));
                return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            switch (status)
            {
                case CoordinatorState.Reconnecting:
                    OnConnectionLost(isSuspended: false);
                    break;
                case CoordinatorState.Suspended:
                    OnConnectionLost(isSuspended: true);
                    break;
                case CoordinatorState.Connected:
                    _ = RestoreCoordinatorData();
                    break;
            }
        });

        // The message is read here, on the thread of the state change, while it still belongs to it
        void PostDisconnect(string message, Icon icon = Icon.Info) =>
            Dispatcher.UIThread.Post(() => _ = DisconnectFromCoordinator(message, icon));
    }
}
