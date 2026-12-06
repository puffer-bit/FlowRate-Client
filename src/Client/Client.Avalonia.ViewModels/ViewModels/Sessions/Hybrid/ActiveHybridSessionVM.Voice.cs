using System.Threading.Tasks;
using Client.Application.Ports;
using Client.Application.Sessions.Hybrid;
using Client.Application.Sounds;
using Client.Avalonia.Localization;
using Client.Core.Coordinator;
using Client.Core.Settings;
using Client.ViewModels.Notifications;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// The microphone and the voices of the session we are in.
/// </summary>
public partial class ActiveHybridSessionVM
{
    // Set while the microphone starts: a press that retries it must not ask for a second producer
    // while the connection starts it
    private int _isVoiceStarting;

    /// <summary>
    /// Starts the microphone on a new transport. The voices and the microphone stay the way the user
    /// left them on this coordinator. Does nothing while it is already starting.
    /// </summary>
    private async Task StartVoiceAsync()
    {
        if (System.Threading.Interlocked.Exchange(ref _isVoiceStarting, 1) == 1)
            return;

        try
        {
            await StartVoiceCoreAsync();
        }
        finally
        {
            System.Threading.Volatile.Write(ref _isVoiceStarting, 0);
        }
    }

    private async Task StartVoiceCoreAsync()
    {
        var settings = await _audioService.GetSettingsAsync();
        var device = await _audioService.ResolveInputDeviceAsync();

        // The microphone stays off while the voices are: who hears nobody is not heard either. Nor is who is away
        var isMuted = _connection.IsSoundMuted || _connection.IsAfk
                      || await _coordinatorStates.IsMicrophoneMutedAsync(CoordinatorInstanceId);

        // Started once the transport is up, the host let us in and the roles let us speak, and again after every
        // reconnect; a failure is told through OnMediaFailed
        await _connection.StartVoiceAsync(new DeviceAudioInput(device?.Id), VoiceOptions(settings) with { IsMuted = isMuted });
    }

    private static HybridVoiceOptions VoiceOptions(AudioSettings settings) => new()
    {
        Volume = settings.InputVolume,
        VoiceGate = settings.ActiveVoiceGate,
        NoiseSuppression = settings.NoiseSuppression,
        EchoCancellation = settings.IsEchoCancellationEnabled,
        AutoGainControl = settings.IsAutoGainControlEnabled
    };

    private void HandleMicroState(PeerMicrophoneMuteChangedEvent notification)
    {
        if (notification.SessionId != Model.Id)
            return;

        global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            ParticipantsListVM.UpdateMicrophoneMuted(notification.UserId, notification.IsMuted);
            if (notification.UserId == _coordinatorSession.GetCurrentUser().Id)
                StatusBar.IsMicrophoneOn = !notification.IsMuted;
        });
    }

    /// <summary>
    /// The first press starts the voice; later presses only mute and unmute it, which pauses the
    /// producer on the SFU instead of closing it. What the user chose here is remembered, and is
    /// what the microphone returns to when the voices are turned back on.
    /// </summary>
    private async Task ToggleMicrophone()
    {
        if (!CanSpeak)
        {
            if (_hybridSession.IsVoiceStarted && !_hybridSession.IsMicrophoneMuted)
                await SetMicrophoneMutedAsync(true);
            return;
        }

        // A microphone that failed to start is tried again, otherwise it would stay off for the rest
        // of the session. It comes back muted or not as the user left it, like after a reconnect
        if (!_hybridSession.IsVoiceStarted)
        {
            if (CanSpeak)
                await StartVoiceAsync();

            return;
        }

        // With the voices off the microphone is off because of them, so the press asks to talk
        // again: both come back
        // Away the microphone is always off, so the press brings the user back to talk, and to hear
        if (_connection.IsAfk)
        {
            await _coordinatorStates.SetMicrophoneMutedAsync(CoordinatorInstanceId, false);
            await _coordinatorStates.SetSoundMutedAsync(CoordinatorInstanceId, false);
            await ToggleAfk();
            return;
        }

        if (_connection.IsSoundMuted)
        {
            await _coordinatorStates.SetMicrophoneMutedAsync(CoordinatorInstanceId, false);
            await ToggleSound();
            return;
        }

        var mute = !_hybridSession.IsMicrophoneMuted;

        if (await SetMicrophoneMutedAsync(mute))
        {
            _sounds.Play(mute ? SoundEvent.Mute : SoundEvent.Unmute);
            await _coordinatorStates.SetMicrophoneMutedAsync(CoordinatorInstanceId, mute);
        }
    }

    /// <returns>False when the microphone stayed as it was, which the user is told about.</returns>
    private async Task<bool> SetMicrophoneMutedAsync(bool mute)
    {
        var muteResult = await _connection.SetMicrophoneMutedAsync(mute);

        // A rejection is reported by the main window
        if (!(muteResult.IsSuccess || muteResult.IsRejected))
        {
            ShowPopUp(NotificationPopUpVM.PopUpType.Error,
                Strings.Format(mute ? "hybrid.microphone.muteFailed" : "hybrid.microphone.unmuteFailed",
                    ("reason", muteResult)), "MicrophoneMuteFailed");
        }

        return muteResult.IsSuccess;
    }

    /// <summary>
    /// Silences the voices of the session, or brings them back; the others see that we do not hear
    /// them. The microphone goes off with the voices and returns to what the user chose for it.
    /// </summary>
    private async Task ToggleSound()
    {
        // Away nothing is heard, so the press brings the user back to hear
        if (_connection.IsAfk)
        {
            await _coordinatorStates.SetSoundMutedAsync(CoordinatorInstanceId, false);
            await ToggleAfk();
            return;
        }

        var mute = !_connection.IsSoundMuted;

        _sounds.Play(mute ? SoundEvent.Deafen : SoundEvent.Undeafen);
        await SetSoundMutedAsync(mute);
        await _coordinatorStates.SetSoundMutedAsync(CoordinatorInstanceId, mute);

        if (!_hybridSession.IsVoiceStarted)
            return;

        // Not remembered as the choice of the user: the microphone is only off for as long as the voices are
        if (mute)
        {
            if (!_hybridSession.IsMicrophoneMuted)
                await SetMicrophoneMutedAsync(true);
        }
        else
        {
            await RestoreMicrophoneAsync();
        }
    }

    /// <summary>Silences the voices of the session or brings them back, here whatever the server answers.</summary>
    private async Task SetSoundMutedAsync(bool mute)
    {
        StatusBar.IsSoundOn = !mute;

        var result = await _connection.SetSoundMutedAsync(mute);

        // A rejection is reported by the main window
        if (!(result.IsSuccess || result.IsRejected))
        {
            ShowPopUp(NotificationPopUpVM.PopUpType.Error,
                Strings.Format("hybrid.sound.muteFailed", ("reason", result)), "SoundMuteFailed");
        }
    }

    /// <summary>
    /// Turns the microphone back on once nothing keeps it off but the choice of the user, which may be off too.
    /// </summary>
    private async Task RestoreMicrophoneAsync()
    {
        if (CanSpeak && _hybridSession.IsMicrophoneMuted
            && !await _coordinatorStates.IsMicrophoneMutedAsync(CoordinatorInstanceId))
            await SetMicrophoneMutedAsync(false);
    }

    private string CoordinatorInstanceId => _coordinatorSession.GetCurrentUser().CoordinatorInstanceId;

    /// <summary>
    /// Applies a change made in the settings to the microphone: the gain and the gate at once, the device and its
    /// processing switched on the running voice. Kept by the connection for the next start.
    /// </summary>
    private void OnAudioSettingsChanged(AudioSettings settings)
    {
        _connection.SetVoiceVolume(settings.InputVolume);
        _connection.SetVoiceGate(settings.ActiveVoiceGate);
        _ = ApplyMicrophoneInputAsync(settings);
    }

    private async Task ApplyMicrophoneInputAsync(AudioSettings settings)
    {
        var device = await _audioService.ResolveInputDeviceAsync();
        await _connection.ChangeVoiceAsync(new DeviceAudioInput(device?.Id), VoiceOptions(settings));
    }
}
