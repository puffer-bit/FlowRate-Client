using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Client.Avalonia.Localization;
using Shared.Validation;
using ReactiveUI;
using Client.Core.Sessions.Hybrid;
using Avalonia.Threading;
using Client.Application.Events;
using Client.ViewModels.Sessions.Hybrid.Events;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// The bar of the session: what it shows and the commands of its buttons. It doesn't know the parts of the session:
/// ActiveHybridSessionVM gives it the commands and keeps its state in step with theirs.
/// </summary>
public sealed class HybridSessionStatusBarVM : ReactiveObject, IEventHandler<LanguageChangedEvent>
{
    private static readonly TimeSpan MutedSpeechBlinkInterval = TimeSpan.FromMilliseconds(400);

    // The last state shown, to put the new name into its text
    private HybridSessionState? _state;
    private DispatcherTimer? _mutedSpeechBlink;

    /// <summary>The menu of a right click on the microphone button; null where nothing can be chosen.</summary>
    public AudioDeviceMenuVM? MicrophoneMenu { get; init; }

    /// <summary>The menu of a right click on the sound button.</summary>
    public AudioDeviceMenuVM? OutputMenu { get; init; }

    /// <summary>
    /// The quality of the connection and its history.
    /// </summary>
    public HybridSessionStatsVM Stats { get; }

    /// <summary>The picture that takes the whole surface now, if any: the bar offers to stop watching it
    /// in place of leaving the session</summary>
    public ScreenStreamVM? ExpandedStream
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(HasExpandedStream));
            this.RaisePropertyChanged(nameof(StopWatchingExpandedLabel));
        }
    }

    public int SessionId { get; init; }
    public bool CanUseCamera { get; init; }

    /// <summary>Why a screen cannot be shared from here, for its disabled button; null when it can.</summary>
    public string? ScreenBlockText
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(BroadcastHint));
        }
    }

    /// <summary>Why the camera cannot be sent from here, for its disabled button; null when it can.</summary>
    public string? CameraBlockText
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(BroadcastHint));
        }
    }

    /// <summary>What the button that repeats the last broadcast does, or why it does not.</summary>
    public string BroadcastHint =>
        (IsBroadcastOn ? null : LastWasCamera ? CameraBlockText : ScreenBlockText) ?? Strings.Get("broadcast.toggle");

    public bool IsBroadcastBusy
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool LastWasCamera
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(IsBroadcastOn));
            this.RaisePropertyChanged(nameof(BroadcastIconKey));
            this.RaisePropertyChanged(nameof(BroadcastCommand));
            this.RaisePropertyChanged(nameof(BroadcastHint));
        }
    }

    public bool IsCameraOn
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(IsBroadcastOn));
            this.RaisePropertyChanged(nameof(BroadcastHint));
        }
    }

    public bool IsBroadcastOn => LastWasCamera ? IsCameraOn : IsScreenShareOn;
    public string BroadcastIconKey => LastWasCamera ? "VideoCameraIcon" : "ScreenShareIcon";

    public string StatusBarText
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    } = Strings.Get("hybrid.status.preparingServices");

    /// <summary>
    /// The state alone, for places that already show the session name next to it. A running call shows
    /// how long it has gone on instead.
    /// </summary>
    public string ShortStatusText
    {
        get => CallStatusText ?? field;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = Strings.Get("hybrid.status.preparing");

    /// <summary>How long the call has been going, or that it waits for the others; null outside a call.</summary>
    public string? CallStatusText
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(ShortStatusText));
        }
    }

    public bool IsLoading
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    } = true;

    /// <summary>Key of a DrawingImage resource from Client.Avalonia.Assets/IconImages.axaml.</summary>
    public string IconKey
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    } = "IInCircleIcon";

    /// <summary>
    /// The media goes through. The connection then shows its quality instead of an icon.
    /// </summary>
    public bool IsConnected
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public string SessionName
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool HasExpandedStream => ExpandedStream != null;

    public string StopWatchingExpandedLabel => Client.Avalonia.Localization.Strings.Get(
        ExpandedStream?.IsCamera == true ? "camera.stopWatching" : "hybrid.screen.stopWatching");

    public bool IsUserListVisible
    {
        get;
        set
        {
            ToggleUserListCommand.Execute(value).Subscribe();
            this.RaiseAndSetIfChanged(ref field, value);
        }
    }

    /// <summary>
    /// Our microphone is being sent to the session.
    /// </summary>
    public bool IsMicrophoneOn
    {
        get;
        set
        {
            if (field == value)
                return;
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(MicrophoneIconKey));
            UpdateMutedSpeechWarning();
        }
    }

    public bool CanSpeak
    {
        get;
        set
        {
            if (field == value)
                return;
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(MicrophoneIconKey));
            UpdateMutedSpeechWarning();
        }
    }

    /// <summary>
    /// The microphone hears us talking while nothing is sent: it is muted, or push to talk is not held.
    /// </summary>
    public bool IsMutedSpeechDetected
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            UpdateMutedSpeechWarning();
        }
    }

    /// <summary>Push to talk is on: the microphone, on for the others, sends only while its key is held.</summary>
    public bool IsPushToTalkEnabled
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            UpdateMutedSpeechWarning();
        }
    }

    /// <summary>The user wants to know when they talk with the microphone off.</summary>
    public bool IsMutedMicrophoneWarningEnabled
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            UpdateMutedSpeechWarning();
        }
    } = true;

    /// <summary>The user wants to know when they talk without holding the key of push to talk.</summary>
    public bool IsPushToTalkWarningEnabled
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            UpdateMutedSpeechWarning();
        }
    } = true;

    // Away nobody is expected to hear us, and without the right to speak the button cannot help
    private bool IsSpeakingWhileMuted => IsMutedSpeechDetected && !IsAfk && CanSpeak
        && (IsMicrophoneOn ? IsPushToTalkEnabled && IsPushToTalkWarningEnabled : IsMutedMicrophoneWarningEnabled);

    /// <summary>
    /// The microphone button blinks while we talk and nobody hears it: lit and unlit in turns, switched at once
    /// and not faded, so it catches the eye.
    /// </summary>
    public bool IsMicrophoneWarningLit
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public string MicrophoneIconKey => !CanSpeak
        ? "ForbiddenMicrophoneIcon"
        : IsMicrophoneOn ? "MicrophoneIcon" : "CrossedMicrophoneIcon";

    /// <summary>
    /// Our own voice is heard by the session right now.
    /// </summary>
    public bool IsSpeaking
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The session is heard. Off while the user silenced all of it, which the others see.
    /// </summary>
    public bool IsSoundOn
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    } = true;

    /// <summary>
    /// We told the others that we are away from the keyboard.
    /// </summary>
    public bool IsAfk
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(AfkHint));
            UpdateMutedSpeechWarning();
        }
    }

    /// <summary>The reason we gave for being away, null without one.</summary>
    public string? AfkReason
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(AfkHint));
        }
    }

    /// <summary>The hint of the button that brings us back, with the reason others see.</summary>
    public string AfkHint => string.IsNullOrEmpty(AfkReason)
        ? Strings.Get("hybrid.afk.back")
        : Strings.Format("hybrid.afk.backWithReason", ("reason", AfkReason));

    /// <summary>The reason typed before going away; optional.</summary>
    public string AfkReasonDraft
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(AfkReasonCounter));
        }
    } = string.Empty;

    /// <summary>How much of the reason is typed, out of how much fits.</summary>
    public string AfkReasonCounter => $"{AfkReasonDraft.Length}/{Limits.ReasonMaxLength}";

    /// <summary>Reasons offered with one press, in the language of the interface.</summary>
    public IReadOnlyList<string> AfkPresets
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = GetAfkPresets();

    /// <summary>
    /// Our screen is being sent to the session.
    /// </summary>
    public bool IsScreenShareOn
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(IsBroadcastOn));
            this.RaisePropertyChanged(nameof(BroadcastHint));
            this.RaisePropertyChanged(nameof(HasViewersDrawing));
        }
    }

    /// <summary>The viewers may draw on the screen we share.</summary>
    public bool CanViewersDraw
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(ViewersDrawingIconKey));
            this.RaisePropertyChanged(nameof(ViewersDrawingHint));
        }
    }

    /// <summary>What we share can be drawn on: a whole monitor, where the lines stay out of the capture.</summary>
    public bool IsDrawingPossible
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(HasViewersDrawing));
        }
    }

    /// <summary>There is a screen of ours to draw on, and a way to let the viewers do it.</summary>
    public bool HasViewersDrawing => IsScreenShareOn && IsDrawingPossible && ToggleViewersDrawingCommand != null;

    public string ViewersDrawingIconKey => CanViewersDraw ? "PencilIcon" : "CrossedPencilIcon";

    public string ViewersDrawingHint => Strings.Get(CanViewersDraw ? "hybrid.drawing.turnOff" : "hybrid.drawing.turnOn");

    /// <summary>Lets all the viewers draw on our screen or stops them; null where they cannot draw.</summary>
    public ReactiveCommand<RxVoid, RxVoid>? ToggleViewersDrawingCommand { get; init; }

    public required ReactiveCommand<RxVoid, RxVoid> ToggleCameraCommand { get; init; }

    /// <summary>Sends the next camera instead of the one sent now, such as the other side of a phone.</summary>
    public required ReactiveCommand<RxVoid, RxVoid> SwitchCameraCommand { get; init; }

    /// <summary>The single broadcast button repeats the last broadcast: the camera's command or the screen's.</summary>
    public ReactiveCommand<RxVoid, RxVoid> BroadcastCommand => LastWasCamera ? ToggleCameraCommand : ToggleScreenShareCommand;

    /// <summary>Brings the others back and stops watching the expanded picture</summary>
    public required ReactiveCommand<RxVoid, RxVoid> StopWatchingExpandedCommand { get; init; }

    /// <summary>Goes away at once with one of <see cref="AfkPresets"/> as the reason.</summary>
    public ReactiveCommand<string, RxVoid> GoAfkWithPresetCommand { get; }
    public required ReactiveCommand<RxVoid, RxVoid> CloseCommand { get; init; }
    public required ReactiveCommand<RxVoid, RxVoid> ToggleMicrophoneCommand { get; init; }
    public required ReactiveCommand<RxVoid, RxVoid> ToggleSoundCommand { get; init; }

    /// <summary>Goes away from the keyboard with <see cref="AfkReasonDraft"/>, or comes back.</summary>
    public ReactiveCommand<RxVoid, RxVoid> ToggleAfkCommand { get; }
    public required ReactiveCommand<RxVoid, RxVoid> ToggleScreenShareCommand { get; init; }

    /// <summary>
    /// Changes what the running share shows and how.
    /// </summary>
    public required ReactiveCommand<RxVoid, RxVoid> ChangeScreenShareCommand { get; init; }
    public required ReactiveCommand<RxVoid, RxVoid> ToggleFullscreenCommand { get; init; }
    public required ReactiveCommand<bool, RxVoid> ToggleUserListCommand { get; init; }

    /// <param name="goAfk">Goes away with the given reason, or comes back; the bar hands it the typed reason.</param>
    public HybridSessionStatusBarVM(string sessionName, HybridSessionStatsVM stats, ReactiveCommand<string?, RxVoid> goAfk)
    {
        SessionName = sessionName;
        Stats = stats;
        ToggleAfkCommand = ReactiveCommand.CreateFromObservable(() => goAfk.Execute(AfkReasonDraft), goAfk.CanExecute);
        GoAfkWithPresetCommand = ReactiveCommand.CreateFromObservable<string, RxVoid>(reason =>
        {
            AfkReasonDraft = reason;
            return ToggleAfkCommand.Execute();
        }, ToggleAfkCommand.CanExecute);
    }

    /// <summary>
    /// Shows the new name of the session, in the status text as well when it names the session.
    /// </summary>
    public void Rename(string sessionName)
    {
        SessionName = sessionName;

        if (_state is HybridSessionState.Connected or HybridSessionState.Failed)
            ChangeStatus(_state.Value);
    }

    // Puts the texts into the language that has just been chosen
    public ValueTask HandleAsync(LanguageChangedEvent evt, CancellationToken ct)
    {
        UpdateTexts();
        return ValueTask.CompletedTask;
    }

    public void ChangeStatus(HybridSessionState newState)
    {
        _state = newState;
        IsConnected = newState == HybridSessionState.Connected;

        if (!IsConnected)
            Stats.ResetQuality();

        switch (newState)
        {
            case HybridSessionState.Connected:
                IsLoading = false;
                IconKey = "MarkIcon";
                StatusBarText = Strings.Format("hybrid.status.connectedTo", ("session", SessionName));
                ShortStatusText = Strings.Get("main.status.connected");
                break;
            case HybridSessionState.Failed:
                IsLoading = false;
                IconKey = "CrossIcon";
                StatusBarText = Strings.Format("hybrid.status.connectionToFailed", ("session", SessionName));
                ShortStatusText = Strings.Get("main.status.connectionFailed");
                break;
            case HybridSessionState.WaitingForNegotiation:
                StatusBarText = Strings.Get("hybrid.status.waitingForRtc");
                ShortStatusText = Strings.Get("hybrid.status.connecting");
                break;
            case HybridSessionState.Reconnecting:
                IsLoading = true;
                StatusBarText = Strings.Get("main.status.connectionLost");
                ShortStatusText = Strings.Get("hybrid.status.reconnecting");
                break;
            case HybridSessionState.WaitingForSfuNode:
                IsLoading = true;
                StatusBarText = Strings.Get("hybrid.status.waitingForVoiceServer");
                ShortStatusText = Strings.Get("hybrid.status.waiting");
                break;
            case HybridSessionState.TimedOut:
                StatusBarText = Strings.Get("main.status.connectionLost");
                ShortStatusText = Strings.Get("hybrid.status.reconnecting");
                break;
            case HybridSessionState.Disconnected:
                StatusBarText = Strings.Get("hybrid.status.disconnected");
                ShortStatusText = Strings.Get("hybrid.status.reconnecting");
                break;
            case HybridSessionState.Canceled:
                IsLoading = false;
                IconKey = "IInCircleIcon";
                StatusBarText = Strings.Get("hybrid.status.canceled");
                ShortStatusText = Strings.Get("hybrid.status.canceled");
                break;
        }
    }

    private void UpdateMutedSpeechWarning()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(UpdateMutedSpeechWarning);
            return;
        }

        if (IsSpeakingWhileMuted)
        {
            if (_mutedSpeechBlink != null)
                return;
            // Lit at once, the first blink does not wait
            IsMicrophoneWarningLit = true;
            _mutedSpeechBlink = new DispatcherTimer { Interval = MutedSpeechBlinkInterval };
            _mutedSpeechBlink.Tick += (_, _) => IsMicrophoneWarningLit = !IsMicrophoneWarningLit;
            _mutedSpeechBlink.Start();
            return;
        }

        _mutedSpeechBlink?.Stop();
        _mutedSpeechBlink = null;
        IsMicrophoneWarningLit = false;
    }

    private static IReadOnlyList<string> GetAfkPresets() =>
    [
        Strings.Get("hybrid.afk.preset.brb"),
        Strings.Get("hybrid.afk.preset.break"),
        Strings.Get("hybrid.afk.preset.food"),
        Strings.Get("hybrid.afk.preset.call")
    ];

    private void UpdateTexts()
    {
        AfkPresets = GetAfkPresets();
        this.RaisePropertyChanged(nameof(AfkHint));
        this.RaisePropertyChanged(nameof(BroadcastHint));
        this.RaisePropertyChanged(nameof(ViewersDrawingHint));

        if (_state != null)
        {
            ChangeStatus(_state.Value);
            return;
        }

        StatusBarText = Strings.Get("hybrid.status.preparingServices");
        ShortStatusText = Strings.Get("hybrid.status.preparing");
    }
}
