using System;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using Client.Application.Coordinator;
using Client.Application.Ports;
using Client.Application.Ports.Repositories;
using Client.Application.Sessions.Hybrid;
using Client.Application.Settings;
using Client.Application.Sounds;
using Client.Avalonia.Localization;
using Client.Core.Settings;
using Client.Services;
using Client.ViewModels.Notifications;
using ReactiveUI;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// Our microphone and the voices we hear: mute, deafen, push to talk, being away (AFK), and pokes from others.
/// Mutes and the away state are remembered per server and restored on every join and reconnect.
/// </summary>
public sealed partial class HybridVoiceVM : ReactiveObject, IDisposable
{
    private readonly HybridSessionContext _context;
    private readonly ICoordinatorSession _coordinator;
    private readonly IHybridSession _session;
    private readonly HybridSessionConnection _connection;
    private readonly HybridPopUpsVM _popUps;
    private readonly IAudioService _audio;
    private readonly ISoundService _sounds;
    private readonly INotificationService _notifications;
    private readonly ICoordinatorStateRepository _coordinatorStates;
    private readonly CompositeDisposable _disposables = new();
    private readonly EventSubscriptions _subscriptions = new();

    // Set while the microphone starts, so that a second press doesn't ask for a second producer meanwhile
    private int _isVoiceStarting;

    /// <summary>Our microphone is being sent to the session.</summary>
    public bool IsMicrophoneOn
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The session is heard. Off while the user silenced all of it, which the others see.</summary>
    public bool IsSoundOn
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = true;

    /// <summary>We told the others that we're away from the keyboard.</summary>
    public bool IsAfk
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The reason we gave for being away, null without one.</summary>
    public string? AfkReason
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>Push to talk is on: the microphone, on for the others, only sends while its key is held.</summary>
    public bool IsPushToTalkEnabled
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The user wants to know when they talk with the microphone off.</summary>
    public bool IsMutedMicrophoneWarningEnabled
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = true;

    /// <summary>The user wants to know when they talk without holding the push-to-talk key.</summary>
    public bool IsPushToTalkWarningEnabled
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = true;

    /// <summary>
    /// The microphone hears us talking while nothing is sent. Set from the audio thread:
    /// whoever shows it moves to the UI thread itself.
    /// </summary>
    public bool IsMutedSpeechDetected
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    private string CoordinatorInstanceId => _context.CoordinatorInstanceId;

    public ReactiveCommand<RxVoid, RxVoid> ToggleMicrophoneCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> ToggleSoundCommand { get; }

    /// <summary>Goes away with the given reason, or comes back.</summary>
    public ReactiveCommand<string?, RxVoid> ToggleAfkCommand { get; }

    public HybridVoiceVM(HybridSessionContext context, ICoordinatorSession coordinator, IHybridSession session,
        HybridSessionConnection connection, HybridPopUpsVM popUps,
        IAudioService audio, ISoundService sounds, INotificationService notifications,
        ICoordinatorStateRepository coordinatorStates)
    {
        _context = context;
        _coordinator = coordinator;
        _session = session;
        _connection = connection;
        _popUps = popUps;
        _audio = audio;
        _sounds = sounds;
        _notifications = notifications;
        _coordinatorStates = coordinatorStates;

        var isConnected = context.WatchProperty(nameof(HybridSessionContext.IsTransportConnected),
            c => c.IsTransportConnected);
        var canSpeak = context.WatchProperties(nameof(HybridSessionContext.IsTransportConnected),
                nameof(HybridSessionContext.IsAdmitted), nameof(HybridSessionContext.CanSpeak))
            .Select(c => c.IsTransportConnected && c.IsAdmitted && c.CanSpeak)
            .DistinctUntilChanged();

        ToggleMicrophoneCommand = ReactiveCommand.CreateFromTask(ToggleMicrophoneAsync, canSpeak);
        ToggleSoundCommand = ReactiveCommand.CreateFromTask(ToggleSoundAsync, isConnected);
        ToggleAfkCommand = ReactiveCommand.CreateFromTask<string?>(ToggleAfkAsync, isConnected);

        // Losing the right to speak turns a live microphone off
        _disposables.Add(context.WatchProperty(nameof(HybridSessionContext.CanSpeak), c => c.CanSpeak)
            .Where(canSpeak => !canSpeak)
            .Subscribe(lost => { _ = MuteAfterLosingSpeechAsync(); }));

        // The status bar decides whether this is worth a warning and moves to the UI thread itself
        _subscriptions.Add(() => session.MutedSpeakingChanged += OnMutedSpeakingChanged,
            () => session.MutedSpeakingChanged -= OnMutedSpeakingChanged);
    }

    /// <summary>
    /// Turns push to talk on while a key is assigned to it: the microphone looks on to the others,
    /// but only sends while the key is held.
    /// </summary>
    public void SetPushToTalkEnabled(bool isEnabled)
    {
        IsPushToTalkEnabled = isEnabled;
        _session.IsPushToTalkHeld = false;
        _session.IsPushToTalkEnabled = isEnabled;
    }

    /// <summary>The push-to-talk key was pressed or released.</summary>
    public void SetPushToTalkHeld(bool isHeld)
    {
        // A held key repeats; only a change makes a sound
        if (!_session.IsPushToTalkEnabled || _session.IsPushToTalkHeld == isHeld)
            return;

        _session.IsPushToTalkHeld = isHeld;

        // A muted microphone sends nothing either way, so the key opens nothing worth a sound
        if (!_session.IsMicrophoneMuted)
            _sounds.Play(isHeld ? SoundEvent.PushToTalkStart : SoundEvent.PushToTalkStop);
    }

    /// <summary>Which warnings about talking while nobody hears us the user wants.</summary>
    public void SetMutedSpeechWarnings(bool microphone, bool pushToTalk)
    {
        IsMutedMicrophoneWarningEnabled = microphone;
        IsPushToTalkWarningEnabled = pushToTalk;
    }

    public void Dispose()
    {
        _subscriptions.Dispose();
        _disposables.Dispose();
        IsMutedSpeechDetected = false;
    }

    private async Task MuteAfterLosingSpeechAsync()
    {
        try
        {
            if (_session.IsVoiceStarted && !_session.IsMicrophoneMuted)
                await SetMicrophoneMutedAsync(true);
        }
        catch
        {
            // The transport may be going down right now, and then there's no microphone left to mute anyway
        }
    }

    /// <summary>
    /// The first press starts the voice; later presses only mute and unmute it, which pauses the producer
    /// on the SFU instead of closing it. The choice is remembered, and it's what the microphone goes back to
    /// when the voices are turned back on.
    /// </summary>
    private async Task ToggleMicrophoneAsync()
    {
        if (!_context.CanSpeak)
        {
            if (_session.IsVoiceStarted && !_session.IsMicrophoneMuted)
                await SetMicrophoneMutedAsync(true);
            return;
        }

        // A microphone that failed to start is tried again, otherwise it would stay off for the rest of the session.
        // It comes back muted or not as the user left it, like after a reconnect.
        if (!_session.IsVoiceStarted)
        {
            await StartVoiceAsync();
            return;
        }

        // Away, the microphone is always off, so the press brings the user back to talk and to hear
        if (_connection.IsAfk)
        {
            await _coordinatorStates.SetMicrophoneMutedAsync(CoordinatorInstanceId, false);
            await _coordinatorStates.SetSoundMutedAsync(CoordinatorInstanceId, false);
            await ToggleAfkAsync(reason: null);
            return;
        }

        // With the voices off, the microphone is off because of them, so the press means "let me talk": both come back
        if (_connection.IsSoundMuted)
        {
            await _coordinatorStates.SetMicrophoneMutedAsync(CoordinatorInstanceId, false);
            await ToggleSoundAsync();
            return;
        }

        // An unmute that waits for the server is taken back by the second press
        var mute = !_session.IsMicrophoneMuted || _connection.IsUnmutePending;
        var isChanged = await SetMicrophoneMutedAsync(mute);

        // Kept as the choice of the user even while it waits
        if (!isChanged && _connection.IsUnmutePending)
            await _coordinatorStates.SetMicrophoneMutedAsync(CoordinatorInstanceId, false);

        if (isChanged)
        {
            _sounds.Play(mute ? SoundEvent.Mute : SoundEvent.Unmute);
            await _coordinatorStates.SetMicrophoneMutedAsync(CoordinatorInstanceId, mute);
        }
    }

    /// <summary>
    /// Silences the voices of the session or brings them back; the others see that we don't hear them.
    /// The microphone goes off with the voices and returns to what the user chose for it.
    /// </summary>
    private async Task ToggleSoundAsync()
    {
        // Away nothing is heard, so the press brings the user back to hear
        if (_connection.IsAfk)
        {
            await _coordinatorStates.SetSoundMutedAsync(CoordinatorInstanceId, false);
            await ToggleAfkAsync(reason: null);
            return;
        }

        var mute = !_connection.IsSoundMuted;

        _sounds.Play(mute ? SoundEvent.Deafen : SoundEvent.Undeafen);
        await SetSoundMutedAsync(mute);
        await _coordinatorStates.SetSoundMutedAsync(CoordinatorInstanceId, mute);

        if (!_session.IsVoiceStarted)
            return;

        // Not remembered as the user's choice: the microphone is only off while the voices are
        if (mute)
        {
            if (!_session.IsMicrophoneMuted)
                await SetMicrophoneMutedAsync(true);
        }
        else
        {
            await RestoreMicrophoneAsync();
        }
    }

    // Does nothing while it's already starting
    private async Task StartVoiceAsync()
    {
        if (Interlocked.Exchange(ref _isVoiceStarting, 1) == 1)
            return;

        try
        {
            var settings = await _audio.GetSettingsAsync();
            var device = await _audio.ResolveInputDeviceAsync();

            // The microphone stays off while the voices are (who hears nobody isn't heard either), and while away
            var isMuted = _connection.IsSoundMuted || _connection.IsAfk
                          || await _coordinatorStates.IsMicrophoneMutedAsync(CoordinatorInstanceId);

            // Started once the transport is up, we're let in and our roles allow speaking, and again after every
            // reconnect; a failure comes back as MediaFailedEvent
            await _connection.StartVoiceAsync(new DeviceAudioInput(device?.Id), VoiceOptions(settings) with { IsMuted = isMuted });
        }
        finally
        {
            Volatile.Write(ref _isVoiceStarting, 0);
        }
    }

    private static HybridVoiceOptions VoiceOptions(AudioSettings settings) => new()
    {
        Volume = settings.InputVolume,
        VoiceGate = settings.ActiveVoiceGate,
        NoiseSuppression = settings.NoiseSuppression,
        EchoCancellation = settings.IsEchoCancellationEnabled,
        AutoGainControl = settings.IsAutoGainControlEnabled
    };

    /// <returns>False when the microphone stayed as it was; the user is told why.</returns>
    private async Task<bool> SetMicrophoneMutedAsync(bool mute)
    {
        var result = await _connection.SetMicrophoneMutedAsync(mute);

        // Waits for the server, and MediaAppliedEvent turns the button on
        if (!mute && result.Error == Shared.Enums.ErrorCode.NotConnected)
        {
            _popUps.Show(NotificationPopUpVM.PopUpType.Info, Strings.Get("hybrid.serverAway.unmute"), "MicrophoneMuteFailed");
            return false;
        }

        // Rejections are reported by the main window
        if (!(result.IsSuccess || result.IsRejected))
            _popUps.ShowError(Strings.Format(mute ? "hybrid.microphone.muteFailed" : "hybrid.microphone.unmuteFailed",
                ("reason", result)), "MicrophoneMuteFailed");

        return result.IsSuccess;
    }

    /// <summary>Silences the voices or brings them back. The button follows right away, whatever the server answers.</summary>
    private async Task SetSoundMutedAsync(bool mute)
    {
        IsSoundOn = !mute;

        var result = await _connection.SetSoundMutedAsync(mute);

        // Rejections are reported by the main window
        if (!(result.IsSuccess || result.IsRejected))
            _popUps.ShowError(Strings.Format("hybrid.sound.muteFailed", ("reason", result)), "SoundMuteFailed");
    }

    /// <summary>Turns the microphone back on once nothing keeps it off but the user's own choice, which may be "off" too.</summary>
    private async Task RestoreMicrophoneAsync()
    {
        if (_context.CanSpeak && _session.IsMicrophoneMuted
            && !await _coordinatorStates.IsMicrophoneMutedAsync(CoordinatorInstanceId))
            await SetMicrophoneMutedAsync(false);
    }

    /// <summary>
    /// Goes away with the reason typed in the bar, or comes back. Remembered per server, like the mutes.
    /// While away no voice is heard (screen sound still is) and the microphone is off; on return both go back
    /// to what the user chose.
    /// </summary>
    private async Task ToggleAfkAsync(string? reason)
    {
        var isAfk = !_connection.IsAfk;

        // On return, the voices and the microphone come back while we still count as away,
        // so neither we nor the others see them blink off between the server's answers
        if (!isAfk)
            await RestoreAfterAfkAsync();

        var result = await _connection.SetAfkAsync(isAfk, isAfk ? reason : null);

        ShowAfk();
        await _coordinatorStates.SetAfkAsync(CoordinatorInstanceId, isAfk, _connection.AfkReason);

        // Kept locally anyway; rejections are reported by the main window
        if (!(result.IsSuccess || result.IsRejected))
            _popUps.ShowError(Strings.Format("hybrid.afk.failed", ("reason", result)), "AfkFailed");

        _sounds.Play(isAfk ? SoundEvent.Afk : SoundEvent.Undeafen);

        if (isAfk)
            await SilenceForAfkAsync();
    }

    /// <summary>
    /// Away stays the way the user left it on this server. Runs before the voice starts, so the voice then starts
    /// with the microphone off.
    /// </summary>
    private async Task RestoreAfkAsync()
    {
        var (isAfk, reason) = _connection.IsAfk
            ? (true, _connection.AfkReason)
            : await _coordinatorStates.GetAfkAsync(CoordinatorInstanceId);

        if (!isAfk)
            return;

        await _connection.SetAfkAsync(true, reason);
        await SilenceForAfkAsync();
        ShowAfk();
    }

    // Not remembered as the user's choice: the voices and the microphone are off only while away
    private async Task SilenceForAfkAsync()
    {
        if (!_connection.IsSoundMuted)
            await SetSoundMutedAsync(true);

        if (_session.IsVoiceStarted && !_session.IsMicrophoneMuted)
            await SetMicrophoneMutedAsync(true);
    }

    private async Task RestoreAfterAfkAsync()
    {
        if (_connection.IsSoundMuted && !await _coordinatorStates.IsSoundMutedAsync(CoordinatorInstanceId))
            await SetSoundMutedAsync(false);

        if (_session.IsVoiceStarted && !_connection.IsSoundMuted)
            await RestoreMicrophoneAsync();
    }

    private void ShowAfk()
    {
        IsAfk = _connection.IsAfk;
        AfkReason = _connection.AfkReason;
    }

    private void OnMutedSpeakingChanged(bool isSpeaking) => IsMutedSpeechDetected = isSpeaking;
}
