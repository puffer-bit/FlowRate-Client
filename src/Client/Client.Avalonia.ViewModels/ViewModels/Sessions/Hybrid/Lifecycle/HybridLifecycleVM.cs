using System;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Client.Application.Coordinator;
using Client.Application.Events;
using Client.Application.Sessions.Hybrid;
using Client.Application.Sounds;
using Client.Avalonia.Localization;
using Client.Core.Coordinator;
using Client.Core.Sessions.Hybrid;
using Client.Services;
using Client.ViewModels.Dialogs;
using Client.ViewModels.Sessions.Hybrid.Events;
using ReactiveUI;
using Shared.Enums;

using Result = Client.ViewModels.Dialogs.Result;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// Joining the session and leaving it: the join itself and what can go wrong with it, the state of the transport,
/// the server changing the session, and us being kicked, moved or turned away.
/// It runs first on the bus, so the others already see the new model and transport state.
/// </summary>
public sealed partial class HybridLifecycleVM : ReactiveObject
{
    private readonly HybridSessionContext _context;
    private readonly ICoordinatorSession _coordinator;
    private readonly IHybridSession _session;
    private readonly HybridSessionConnection _connection;
    private readonly HybridPopUpsVM _popUps;
    private readonly HybridSessionBus _bus;
    private readonly ISoundService _sounds;
    private readonly INotificationService _notifications;
    private readonly PeerStatsService _peerStats;

    /// <summary>The quality of our connection and its history.</summary>
    public HybridSessionStatsVM Stats { get; }

    /// <summary>The state of the connection; null until we've joined.</summary>
    public HybridSessionState? State
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The server let us in, so there's a session to leave when we close.</summary>
    public bool IsJoined { get; private set; }

    public Interaction<MessageBoxVM, Result> ShowMessageBox { get; } = new();

    /// <summary>The session has to end: the user left, joining failed, or the server took us out.</summary>
    public event Action? CloseRequested;

    /// <summary>
    /// Someone moved us into another session. The server has already taken us out of this one and keeps
    /// a place for us there.
    /// </summary>
    public event Action<PeerMovedOutEvent>? MovedOut;

    public HybridLifecycleVM(HybridSessionContext context, ICoordinatorSession coordinator, IHybridSession session,
        HybridSessionConnection connection, HybridSessionStatsVM stats, HybridPopUpsVM popUps,
        HybridSessionBus bus, ISoundService sounds, INotificationService notifications, PeerStatsService peerStats)
    {
        _context = context;
        _coordinator = coordinator;
        _session = session;
        _connection = connection;
        Stats = stats;
        _popUps = popUps;
        _bus = bus;
        _sounds = sounds;
        _notifications = notifications;
        _peerStats = peerStats;
    }

    public async Task JoinAsync()
    {
        if (_context.IsClosed)
            return;

        try
        {
            // Joins, loads the peers and connects the transport, off the UI thread where it matters:
            // the first transport of a run loads the WebRTC plugins while building its pipeline
            await _connection.JoinAsync();
        }
        catch (OperationCanceledException)
        {
            // Left before the server answered; the connection undid the join
            return;
        }
        catch (HybridSessionJoinException exception)
        {
            // Rejections are reported by the main window
            if (!_context.IsClosed && !exception.Result.IsRejected)
            {
                var message = exception.Error switch
                {
                    ErrorCode.SFUUnavailable => Strings.Get("hybrid.join.noVoiceServer"),
                    ErrorCode.SessionFull => Strings.Get("hybrid.join.sessionFull"),
                    _ => Strings.Format("hybrid.join.failed", ("code", exception.Result))
                };

                await ShowMessageBox.Handle(new MessageBoxVM(Icon.Error, Buttons.Ok, message, Strings.Get("common.error")));
            }

            CloseRequested?.Invoke();
            return;
        }
        catch (TimeoutException)
        {
            if (!_context.IsClosed)
            {
                await ShowMessageBox.Handle(new MessageBoxVM(Icon.Error, Buttons.Ok,
                    Strings.Get("hybrid.join.timedOut"), Strings.Get("common.error")));

                // The server may have let us in after all
                if (_context.Model.CallId == null)
                    _ = _coordinator.LeaveSession(_context.Model.Id);
                CloseRequested?.Invoke();
            }

            return;
        }

        if (_context.IsClosed)
            return;

        IsJoined = true;
        _sounds.Play(SoundEvent.Join);
        ApplyState(_session.State);

        // Each part loads what it needs: the peers, the screens already shared, our voice
        await _bus.PublishAsync(new SessionJoinedEvent());
    }

    private void ApplyState(HybridSessionState state)
    {
        State = state;
        _context.IsTransportConnected = state == HybridSessionState.Connected;
    }

    // The server has already taken us out, so we close without leaving
    private async Task OnKickedAsync(PeerKickedEvent kicked)
    {
        IsJoined = false;
        _sounds.Play(SoundEvent.UserKicked);
        CloseRequested?.Invoke();

        var sessionName = _context.Model.Name;

        if (kicked.InitiatorUserId is not { } initiatorId)
        {
            _notifications.Show(NotificationType.Warning, Strings.Get("hybrid.kicked.title"),
                Strings.Format("hybrid.kickedByServer.text", ("session", sessionName), ("reason", kicked.Reason ?? "")));
            return;
        }

        var initiator = await _coordinator.GetUser(initiatorId);
        _notifications.Show(NotificationType.Warning, Strings.Get("hybrid.kicked.title"),
            Strings.Format("hybrid.kicked.text", ("session", sessionName),
                ("user", initiator?.Username ?? initiatorId.ToString())));
    }

    // The server has already taken us out, so we close without leaving, and whoever owns us joins the target
    private void OnMovedOut(PeerMovedOutEvent moved)
    {
        IsJoined = false;
        _sounds.Play(SoundEvent.UserKicked);
        MovedOut?.Invoke(moved);

        // In case nobody joined the target in our place
        CloseRequested?.Invoke();
    }

    // The host turned us away while we waited to be let in; the server has already taken us out
    private async Task OnRejectedAsync(PeerRejectedEvent rejected)
    {
        IsJoined = false;
        _sounds.Play(SoundEvent.UserKicked);
        CloseRequested?.Invoke();

        var initiator = rejected.InitiatorUserId is { } initiatorId
            ? (await _coordinator.GetUser(initiatorId))?.Username ?? initiatorId.ToString()
            : "";
        _notifications.Show(NotificationType.Warning, Strings.Get("hybrid.rejected.title"),
            Strings.Format("hybrid.rejected.text", ("session", _context.Model.Name), ("user", initiator)));
    }
}
