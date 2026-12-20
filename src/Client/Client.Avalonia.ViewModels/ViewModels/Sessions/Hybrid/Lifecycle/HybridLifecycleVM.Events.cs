using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using Client.Application.Coordinator.Users;
using Client.Application.Events;
using Client.Application.Sounds;
using Client.Avalonia.Localization;
using Client.Core.Coordinator;
using Client.Services;
using Client.ViewModels.Dialogs;
using Client.ViewModels.Notifications;
using Client.ViewModels.Sessions.Hybrid.Events;
using Shared.Enums;
using Result = Client.ViewModels.Dialogs.Result;

namespace Client.ViewModels.Sessions.Hybrid;

// The session events this part reacts to. They arrive on the UI thread, in the order set by ActiveHybridSessionVM
public sealed partial class HybridLifecycleVM :
    IEventHandler<SessionStateChangedEvent>, IEventHandler<SessionErrorEvent>,
    IEventHandler<HybridSessionReconfiguredEvent>, IEventHandler<PeerLeftEvent>,
    IEventHandler<StatsSampledEvent>
{
    public ValueTask HandleAsync(SessionStateChangedEvent evt, CancellationToken ct)
    {
        ApplyState(evt.State);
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
