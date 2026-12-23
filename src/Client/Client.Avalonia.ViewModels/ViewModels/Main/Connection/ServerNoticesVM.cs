using System;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Application.Coordinator;
using Client.Application.Ports;
using Client.Avalonia.Localization;
using Client.Core.Coordinator;
using Client.Core.Users;
using Client.Services;
using Client.ViewModels.Dialogs;
using ReactiveUI;
using Shared.Enums;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Main;

/// <summary>
/// What the server tells the user outside of any window: a restart, a newer version, a rejected request, a device
/// added to the account or the end of this one.
/// </summary>
/// <param name="session">The server connected now, if any.</param>
/// <param name="setStatus">Sets the status line by its text key.</param>
/// <param name="manageSecurity">Opens the account security, where a new recovery phrase is made.</param>
public sealed class ServerNoticesVM(
    INotificationService notifications,
    Interaction<MessageBoxVM, Result> showMessageBox,
    Func<ICoordinatorSession?> session,
    Func<string, bool, Task> setStatus,
    ReactiveCommand<RxVoid, RxVoid> manageSecurity)
{
    // Rejections come in bursts, e.g. every request of a rate limited action; one message covers a burst
    private static readonly TimeSpan RejectionMessagePause = TimeSpan.FromSeconds(5);
    private bool _isRejectionMessageShown;
    private DateTimeOffset _nextRejectionMessageTime;

    // The version a coordinator had when last seen in this run: a reconnect to a newer one says so
    private (string Id, string Version)? _knownServerVersion;

    /// <summary>Listens to the session until the subscriptions are cleared.</summary>
    public void Attach(EventSubscriptions subscriptions, ICoordinatorSession connected) => subscriptions
        .Add(() => connected.RequestRejected += OnRequestRejected, () => connected.RequestRejected -= OnRequestRejected)
        .Add(() => connected.DeviceAdded += OnDeviceAdded, () => connected.DeviceAdded -= OnDeviceAdded)
        .Add(() => connected.ServerRestart += OnServerRestart, () => connected.ServerRestart -= OnServerRestart)
        .Add(() => connected.ServerRestartCancelled += OnServerRestartCancelled,
            () => connected.ServerRestartCancelled -= OnServerRestartCancelled);

    // The session disconnects on its own; the user is told why it does not come back
    // A warning stays until its time; going down now is told once, the status line shows the reconnect
    private void OnServerRestart(ServerRestartEvent restart)
    {
        var kind = restart.Reason switch
        {
            ServerRestartReason.Update => "update",
            ServerRestartReason.Shutdown => "shutdown",
            _ => "restart"
        };
        if (restart.At is { } at)
        {
            var left = at - DateTimeOffset.UtcNow;
            notifications.Show(NotificationType.Warning,
                Strings.Format($"server.restart.warning.{kind}",
                    ("time", at.ToLocalTime().ToString("t", System.Globalization.CultureInfo.CurrentCulture))),
                restart.Message, left > TimeSpan.FromSeconds(10) ? left : TimeSpan.FromSeconds(10));
            return;
        }

        notifications.Show(restart.Reason == ServerRestartReason.Shutdown ? NotificationType.Error : NotificationType.Warning,
            Strings.Get($"server.restart.now.{kind}"), restart.Message);
    }

    private void OnServerRestartCancelled() =>
        notifications.Show(NotificationType.Info, Strings.Get("server.restart.cancelled"));

    /// <summary>Tells of a newer version of the server after a reconnect to it.</summary>
    public void NotifyServerUpdate(ICoordinatorSession connected)
    {
        if (connected.CoordinatorModel is not { Id: { } id, ServerVersion: { Length: > 0 } version })
            return;
        if (_knownServerVersion is { } known && known.Id == id && known.Version != version)
            notifications.Show(NotificationType.Info, Strings.Format("server.updated", ("version", version)));
        _knownServerVersion = (id, version);
    }

    /// <summary>The session dropped the key of this device: the user is told why it is offline now.</summary>
    public void TellDeviceEnded(Shared.Enums.Auth.DeviceEndReason? reason) => Dispatcher.UIThread.Post(async () =>
    {
        await setStatus("main.status.offline", false);
        await showMessageBox.Handle(new MessageBoxVM(Icon.Warning, Buttons.Ok,
            Strings.Get(reason == null ? "main.deviceEnded.notFound" : "main.deviceEnded.revoked"),
            Strings.Get("main.deviceEnded.title")));
    });

    /// <summary>
    /// A device was added to the account, maybe not by the user: they are asked, and "not me" removes it and offers a
    /// new recovery phrase, which the one who added it may know.
    /// </summary>
    private void OnDeviceAdded(AccountDevice device)
    {
        Dispatcher.UIThread.Post(async () =>
        {
            if (session() is not { } current)
                return;

            var method = Strings.Get("devices.addedBy." + device.AddedBy);
            var answer = await showMessageBox.Handle(new MessageBoxVM(Icon.Warning, Buttons.YesNo,
                Strings.Format("main.deviceAdded.question", ("device", device.DeviceName), ("platform", device.Platform),
                    ("method", method), ("address", device.LastAddress ?? "?")),
                Strings.Get("main.deviceAdded.title")));
            if (answer != Result.No)
                return;

            var revoked = await current.RevokeAccountDevice(device.Id);
            await showMessageBox.Handle(new MessageBoxVM(revoked.IsSuccess ? Icon.Info : Icon.Error, Buttons.Ok,
                Strings.Get(revoked.IsSuccess ? "main.deviceAdded.removed" : "main.deviceAdded.removeFailed"),
                Strings.Get("main.deviceAdded.title")));
            // A new recovery phrase is made there: the one who added the device may know the old one
            await manageSecurity.Execute();
        });
    }

    private void OnRequestRejected(RequestFailedException exception)
    {
        Dispatcher.UIThread.Post(async () =>
        {
            // The reconnect attempts are already shown in the status line
            if (session()?.ConnectionStatus == CoordinatorState.Reconnecting)
                return;

            if (_isRejectionMessageShown || DateTimeOffset.UtcNow < _nextRejectionMessageTime)
                return;

            _isRejectionMessageShown = true;

            try
            {
                await showMessageBox.Handle(new MessageBoxVM(Icon.Warning, Buttons.Ok,
                    RequestRejectionMessages.Get(exception.Code), RequestRejectionMessages.Title));
            }
            finally
            {
                _isRejectionMessageShown = false;
                _nextRejectionMessageTime = DateTimeOffset.UtcNow + RejectionMessagePause;
            }
        });
    }
}
