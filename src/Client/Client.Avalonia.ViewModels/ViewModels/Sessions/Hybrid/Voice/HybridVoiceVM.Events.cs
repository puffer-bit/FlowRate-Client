using System.Threading;
using System.Threading.Tasks;
using Client.Application.Events;
using Client.Application.Ports;
using Client.Application.Sessions.Hybrid;
using Client.Application.Sounds;
using Client.Avalonia.Localization;
using Client.Core.Coordinator;
using Client.Core.Sessions.Hybrid;
using Client.Services;
using Client.ViewModels.Sessions.Hybrid.Events;
using Client.ViewModels.Notifications;

namespace Client.ViewModels.Sessions.Hybrid;

// The session events this part reacts to. They arrive on the UI thread, in the order set by ActiveHybridSessionVM
public sealed partial class HybridVoiceVM :
    IEventHandler<SessionJoinedEvent>, IEventHandler<SessionStateChangedEvent>,
    IEventHandler<MediaAppliedEvent>, IEventHandler<MediaFailedEvent>,
    IEventHandler<PeerMicrophoneMuteChangedEvent>, IEventHandler<AudioSettingsChangedEvent>,
    IEventHandler<PeerPokedEvent>
{
    // Asks the connection for what the user left on this server: away, the silenced voices, the microphone.
    // The connection starts them once the transport is up and we're let in, and brings them back after every reconnect.
    public async ValueTask HandleAsync(SessionJoinedEvent evt, CancellationToken ct)
    {
        if (_context.IsClosed)
            return;

        await RestoreAfkAsync();

        if (!_connection.IsSoundMuted && await _coordinatorStates.IsSoundMutedAsync(CoordinatorInstanceId))
            await SetSoundMutedAsync(true);

        if (!_context.IsClosed)
            await StartVoiceAsync();
    }

    // A transport that went down takes our tracks with it; the connection restarts them on the next one
    // and then MediaAppliedEvent turns the button back on
    public ValueTask HandleAsync(SessionStateChangedEvent evt, CancellationToken ct)
    {
        if (evt.State is HybridSessionState.Failed or HybridSessionState.Disconnected or HybridSessionState.Reconnecting
            or HybridSessionState.WaitingForSfuNode)
            IsMicrophoneOn = false;
        return ValueTask.CompletedTask;
    }

    public ValueTask HandleAsync(MediaAppliedEvent evt, CancellationToken ct)
    {
        IsMicrophoneOn = _session.IsVoiceStarted && !_session.IsMicrophoneMuted;
        IsSoundOn = !_connection.IsSoundMuted;
        ShowAfk();
        return ValueTask.CompletedTask;
    }

    public ValueTask HandleAsync(MediaFailedEvent evt, CancellationToken ct)
    {
        // Rejections are reported by the main window
        if (evt.Kind == HybridMediaKind.Voice && !evt.Result.IsRejected)
            _popUps.ShowError(Strings.Format("hybrid.microphone.startFailed", ("reason", evt.Result)), "MicrophoneStartFailed");
        return ValueTask.CompletedTask;
    }

    public ValueTask HandleAsync(PeerMicrophoneMuteChangedEvent evt, CancellationToken ct)
    {
        if (evt.UserId == _context.CurrentUserId)
            IsMicrophoneOn = !evt.IsMuted;
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Applies a change made in the settings: gain and gate right away, the device and its processing
    /// switched on the running voice. The connection keeps them for the next start too.
    /// </summary>
    public async ValueTask HandleAsync(AudioSettingsChangedEvent evt, CancellationToken ct)
    {
        _connection.SetVoiceVolume(evt.Settings.InputVolume);
        _connection.SetVoiceGate(evt.Settings.ActiveVoiceGate);

        var device = await _audio.ResolveInputDeviceAsync();
        await _connection.ChangeVoiceAsync(new DeviceAudioInput(device?.Id), VoiceOptions(evt.Settings));
    }

    public async ValueTask HandleAsync(PeerPokedEvent poked, CancellationToken ct)
    {
        var initiator = await _coordinator.GetUser(poked.InitiatorUserId);
        var name = initiator?.Username ?? poked.InitiatorUserId.ToString();

        _sounds.Play(SoundEvent.Poke);
        var text = poked.Message ?? Strings.Get("hybrid.poked.noMessage");
        _notifications.Show(NotificationType.Info, Strings.Format("hybrid.poked.title", ("user", name)), text,
            sender: new ToastSender(name, initiator?.AvatarUrl, text));
    }
}
