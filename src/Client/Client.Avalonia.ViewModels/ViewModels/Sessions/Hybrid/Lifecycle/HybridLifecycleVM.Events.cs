using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Client.Application.Events;
using Client.Application.Sessions.Hybrid;
using Client.Avalonia.Localization;
using Client.Core.Coordinator;
using Client.Core.Sessions.Hybrid;
using Client.Services;
using Client.ViewModels.Sessions.Hybrid.Events;

namespace Client.ViewModels.Sessions.Hybrid;

// The session events this part reacts to. They arrive on the UI thread, in the order set by ActiveHybridSessionVM
public sealed partial class HybridLifecycleVM :
    IEventHandler<SessionStateChangedEvent>, IEventHandler<SessionErrorEvent>,
    IEventHandler<HybridSessionReconfiguredEvent>, IEventHandler<PeerLeftEvent>,
    IEventHandler<StatsSampledEvent>, IEventHandler<ServerAwayChangedEvent>
{
    public ValueTask HandleAsync(SessionStateChangedEvent evt, CancellationToken ct)
    {
        ApplyState(evt.State);

        // The call ended while we were away, or goes on from another device: there is nothing to return to
        if (evt.State == HybridSessionState.Failed && _context.Model.CallId is { } callId && !_context.IsClosed)
        {
            if (_coordinator.ChatCalls.GetValueOrDefault(_context.Model.Id)?.CallId != callId)
                _notifications.Show(NotificationType.Info, Strings.Get("calls.ended"), _context.Model.Name);

            CloseRequested?.Invoke();
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask HandleAsync(ServerAwayChangedEvent evt, CancellationToken ct)
    {
        _context.IsServerAway = evt.IsAway;
        return ValueTask.CompletedTask;
    }

    // HybridMyScreenVM and HybridMyCameraVM clean up after their own capture; the error is shown here for all
    public ValueTask HandleAsync(SessionErrorEvent evt, CancellationToken ct)
    {
        _popUps.ShowError(HybridSessionMessages.Get(evt.Error), "MediaError");
        return ValueTask.CompletedTask;
    }

    public async ValueTask HandleAsync(HybridSessionReconfiguredEvent evt, CancellationToken ct)
    {
        // A call session follows its call instead: the server's model has neither the call nor its name
        if (_context.Model.CallId != null)
            return;

        var isMediaChanged = evt.Model.Media != _context.Model.Media;

        _context.Model = evt.Model;

        // The connection restarts our tracks with the new settings and the others restart theirs
        if (isMediaChanged)
            await _bus.PublishAsync(new SessionMediaChangedEvent());
    }

    public ValueTask HandleAsync(StatsSampledEvent evt, CancellationToken ct)
    {
        Stats.Add(evt.Sample);
        _peerStats.Add(_context.Model.Id, evt.Sample);
        return ValueTask.CompletedTask;
    }

    // Only our own leaving; HybridPeersVM and HybridWatchVM take care of the others
    public async ValueTask HandleAsync(PeerLeftEvent evt, CancellationToken ct)
    {
        if (evt.UserId != _context.CurrentUserId || _context.IsClosed)
            return;

        switch (evt)
        {
            case PeerKickedEvent kicked:
                await OnKickedAsync(kicked);
                break;
            case PeerMovedOutEvent moved:
                OnMovedOut(moved);
                break;
            case PeerRejectedEvent rejected:
                await OnRejectedAsync(rejected);
                break;
            default:
                IsJoined = false;
                CloseRequested?.Invoke();
                break;
        }
    }
}
