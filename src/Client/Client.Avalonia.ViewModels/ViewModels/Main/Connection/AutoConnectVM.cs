using System;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using Client.Application.Coordinator;
using Client.Application.Settings;
using Client.Avalonia.Localization;
using Client.Core.Coordinator;
using Client.Core.Settings;
using Client.ViewModels.Dialogs;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Client.ViewModels.Main;

public enum AutoConnectOutcome
{
    /// <summary>Connected and the account saved: the session is the owner's to use now.</summary>
    Connected,

    /// <summary>The account has no device here, or its device ended: the user logs in again in the connect window.</summary>
    NeedsLogin,

    /// <summary>Failed and told, declined, skipped or replaced by another connection: there is nothing left to do.</summary>
    GaveUp
}

public readonly record struct AutoConnectResult(AutoConnectOutcome Outcome, ICoordinatorSession? Session = null);

/// <summary>
/// Connects to a saved account without asking, as at start: tries again a few times while the network may still be
/// coming, confirms an unknown certificate, tells a failure and saves the account once it is in.
/// </summary>
/// <param name="prepareSession">Called on a new session before it connects, so it can ask for a login.</param>
/// <param name="isReplaced">Another connection took the place of this one meanwhile, made by the user.</param>
/// <param name="setStage">Shows the step on the startup screen: the server name, then the text it stands in.</param>
public sealed partial class AutoConnectVM(
    ICoordinatorFactory coordinatorFactory,
    IAccountingService accounting,
    IBehaviorService behaviorService,
    StatusLineVM statusLine,
    Interaction<MessageBoxVM, Result> showMessageBox,
    Action<ICoordinatorSession> prepareSession,
    Func<bool> isReplaced,
    Action<string?, string> setStage,
    ILogger logger)
{
    // The network of a phone that has just woken up or moved to another one is often not there yet when
    // the application starts, and a desktop may start before its network too: a failure the network can
    // explain is tried again a few times before it is told
    private static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(4),
        TimeSpan.FromSeconds(8)
    ];

    private Task SetStatus(string key, bool isActive) => statusLine.SetAsync(() => Strings.Get(key), isActive);

    /// <param name="skipped">
    /// Cancelled when the user skips the connection at start: whatever is left of it is given up without a word.
    /// </param>
    public async Task<AutoConnectResult> ConnectAsync(SavedCoordinatorModel coordinator, SavedUserModel user,
        CancellationToken skipped = default)
    {
        string Connecting() => Strings.Format("main.status.connecting", ("host", coordinator.Address),
            ("port", coordinator.Port), ("user", user.Username));

        if (LoginPlan.For(user) is not { } plan)
            return new(AutoConnectOutcome.NeedsLogin);

        var serverName = coordinator.Name is { Length: > 0 } name ? name : coordinator.Address;
        setStage(serverName, Strings.Format("main.startup.stage.connecting", ("host", serverName)));
        await statusLine.SetAsync(Connecting, true);
        var session = coordinatorFactory.CreateCoordinatorSession();
        prepareSession(session);
        if (!await ConnectWithRetriesAsync(session, coordinator, user, plan, skipped))
            return new(AutoConnectOutcome.GaveUp);

        if (session.ConnectionStatus == CoordinatorState.CertificateNotTrusted)
        {
            if (!await CertificateTrustMessages.ConfirmTrustAsync(session, showMessageBox) || skipped.IsCancellationRequested)
            {
                await SetStatus("main.status.offline", false);
                session.Dispose();
                return new(AutoConnectOutcome.GaveUp);
            }

            await statusLine.SetAsync(Connecting, true);
            if (!await ConnectWithRetriesAsync(session, coordinator, user, plan, skipped))
                return new(AutoConnectOutcome.GaveUp);
        }

        // The device ended while the app was closed: the user logs in again, told why in the connect window
        if (session.ConnectionStatus == CoordinatorState.DeviceEnded)
        {
            session.Dispose();
            // The saved account is marked before the connect window lists it
            await accounting.ForgetDeviceAsync(coordinator.CoordinatorId, user.Id, LoginLostReason.NotFound);
            await SetStatus("main.status.offline", false);
            return new(AutoConnectOutcome.NeedsLogin);
        }

        if (session.ConnectionStatus != CoordinatorState.Connected)
        {
            await SetStatus("main.status.connectionFailed", false);
            // Given up by the user: there is nothing to tell them
            if (session.ConnectionStatus != CoordinatorState.AuthenticationNeeded)
                await showMessageBox.Handle(session.ConnectionStatus == CoordinatorState.CoordinatorMismatch
                    ? CertificateTrustMessages.CreateMismatchMessage(session.CoordinatorMismatch)
                    : new MessageBoxVM(Icon.Error, Buttons.Ok,
                        Strings.Get(session.ConnectionStatus == CoordinatorState.PasskeyRequired
                            ? "connect.failed.passkeyRequired"
                            : "main.autoConnect.failed"), Strings.Get("main.autoConnect.failedTitle")));
            session.Dispose();
            return new(AutoConnectOutcome.GaveUp);
        }

        // Skipped while the login was finishing: the interface is offline already
        if (skipped.IsCancellationRequested || isReplaced())
        {
            await session.Disconnect();
            session.Dispose();
            return new(AutoConnectOutcome.GaveUp);
        }

        try
        {
            // An account of the earlier protocol has just moved over: it has a device and a new recovery phrase now
            var credentials = session.GetCurrentUserCredentials();
            var newPhrase = session.TakeNewRecoveryPhrase();
            await accounting.SaveCoordinatorInstanceAsync(coordinator, new SavedUserModel
            {
                CoordinatorId = coordinator.CoordinatorId,
                Id = credentials.Id,
                Username = credentials.Username,
                Password = user.Password,
                DeviceId = credentials.DeviceId,
                DeviceKey = credentials.DeviceKey,
                RecoveryPhrase = newPhrase,
                IsRecoveryPhraseSaved = newPhrase == null && user.IsRecoveryPhraseSaved
            });
            await behaviorService.RecordConnectionAsync(coordinator.CoordinatorId, credentials.Id);
        }
        catch (Exception exception)
        {
            LogSuccessfulConnectionSaveFailed(exception, coordinator.CoordinatorId);
        }

        return new(AutoConnectOutcome.Connected, session);
    }

    private static bool CanRetry(CoordinatorState state) => state is CoordinatorState.Failed
        or CoordinatorState.TimedOut or CoordinatorState.Disconnected or CoordinatorState.InternalServerError
        or CoordinatorState.HeartbeatTimedOut or CoordinatorState.HeartbeatServerShutdown;

    /// <returns>
    /// False when another connection took the place of this one meanwhile, made by the user from the
    /// connect window, or when the user skipped it at start: the session is disposed and there is nothing to tell.
    /// </returns>
    private async Task<bool> ConnectWithRetriesAsync(ICoordinatorSession session, SavedCoordinatorModel coordinator,
        SavedUserModel user, LoginPlan plan, CancellationToken skipped)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await session.Connect(coordinator.Address, coordinator.Port, user.Password, plan,
                    coordinator.CoordinatorId);
            }
            catch (Exception exception)
            {
                // The state of the session is Failed then, which is retried or told below
                LogAttemptFailed(exception, coordinator.CoordinatorId, attempt);
            }

            if (isReplaced() || skipped.IsCancellationRequested)
            {
                session.Dispose();
                return false;
            }

            if (!CanRetry(session.ConnectionStatus) || attempt > RetryDelays.Length)
                return true;

            var delay = RetryDelays[attempt - 1];
            LogRetry(coordinator.CoordinatorId, attempt, session.ConnectionStatus, delay);
            var next = attempt + 1;
            setStage(null, Strings.Format("main.startup.stage.connectingAttempt", ("attempt", next)));
            await statusLine.SetAsync(() => Strings.Format("main.status.autoConnectAttempt",
                ("host", coordinator.Address), ("port", coordinator.Port), ("attempt", next)), true);
            try
            {
                await Task.Delay(delay, skipped);
            }
            catch (OperationCanceledException)
            {
                // Told by the skip itself
            }

            if (isReplaced() || skipped.IsCancellationRequested)
            {
                session.Dispose();
                return false;
            }
        }
    }

    [LoggerMessage(LogLevel.Warning, "[{Coordinator}] Failed to remember the successful connection")]
    private partial void LogSuccessfulConnectionSaveFailed(Exception exception, string coordinator);

    [LoggerMessage(LogLevel.Information, "[{Coordinator}] Auto connection attempt {Attempt} failed with {State}, trying again in {Delay}")]
    private partial void LogRetry(string coordinator, int attempt, CoordinatorState state, TimeSpan delay);

    [LoggerMessage(LogLevel.Warning, "[{Coordinator}] Auto connection attempt {Attempt} failed")]
    private partial void LogAttemptFailed(Exception exception, string coordinator, int attempt);
}
