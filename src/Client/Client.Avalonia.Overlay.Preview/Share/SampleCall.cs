using System;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Client.Core.Sessions.Hybrid;
using Client.ViewModels.Dialogs;
using Client.ViewModels.Sessions.Hybrid;
using ReactiveUI;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.Avalonia.Overlay.Preview;

/// <summary>
/// Our side of the made-up call in the view model of the client's call bar: the buttons work and our row in the list
/// follows them, but nothing is heard or sent. UI thread.
/// </summary>
internal sealed class SampleCall
{
    private readonly SampleMembers _members;
    private bool _isMicrophoneMuted;
    private bool _isSoundMuted;

    public SampleCall(SampleMembers members, SampleScreenShare screen, SampleDrawing drawing)
    {
        _members = members;
        Screen = screen;
        Bar = new HybridSessionStatusBarVM("FlowRate", new HybridSessionStatsVM(), ReactiveCommand.Create<string?>(ToggleAfk))
        {
            CanSpeak = true,
            CanUseCamera = true,
            ToggleMicrophoneCommand = ReactiveCommand.Create(ToggleMicrophone),
            ToggleSoundCommand = ReactiveCommand.Create(ToggleSound),
            ToggleScreenShareCommand = ReactiveCommand.CreateFromTask(screen.ToggleAsync),
            ChangeScreenShareCommand = ReactiveCommand.CreateFromTask(screen.ChooseAsync),
            ToggleCameraCommand = ReactiveCommand.Create(ToggleCamera),
            CanViewersDraw = drawing.IsAllowed,
            IsDrawingPossible = true,
            ToggleViewersDrawingCommand = ReactiveCommand.Create(() => { drawing.IsAllowed = !drawing.IsAllowed; }),
            CloseCommand = ReactiveCommand.CreateFromTask(LeaveAsync),
            // The overlay has no buttons for these
            SwitchCameraCommand = ReactiveCommand.Create(() => { }),
            StopWatchingExpandedCommand = ReactiveCommand.Create(() => { }),
            ToggleFullscreenCommand = ReactiveCommand.Create(() => { }),
            ToggleUserListCommand = ReactiveCommand.Create<bool>(_ => { })
        };
        Bar.ChangeStatus(HybridSessionState.Connected);

        drawing.AllowedChanged += () => Bar.CanViewersDraw = drawing.IsAllowed;
        screen.Started += _ => ShowScreen();
        screen.Stopped += _ => ShowScreen();
        // We may have left and joined again
        members.Peers.CollectionChanged += (_, _) => ShowOwnState();
        ShowOwnState();
    }

    public HybridSessionStatusBarVM Bar { get; }

    public SampleScreenShare Screen { get; }

    /// <summary>The view registered last answers: the main window, or the overlay while it is open.</summary>
    public Interaction<MessageBoxVM, Result> ShowMessageBox { get; } = new();

    public async Task LeaveAsync()
    {
        var question = new MessageBoxVM(Icon.Question, Buttons.YesNo, "The others will stay in the call.", "Leave the call?");

        if (await ShowMessageBox.Handle(question) != Result.Yes)
            return;

        Bar.IsCameraOn = false;
        _members.LeaveCall();
        await Screen.StopAsync();
    }

    // The three depend on each other as they do in the client: a press that needs us back or hearing brings that too
    private void ToggleMicrophone()
    {
        if (Bar.IsAfk)
            SetAfk(false, null);
        else if (_isSoundMuted)
            _isSoundMuted = false;
        else
            _isMicrophoneMuted = !_isMicrophoneMuted;
        ShowOwnState();
    }

    private void ToggleSound()
    {
        if (Bar.IsAfk)
            SetAfk(false, null);
        else
            _isSoundMuted = !_isSoundMuted;
        ShowOwnState();
    }

    private void ToggleAfk(string? reason)
    {
        SetAfk(!Bar.IsAfk, reason);
        ShowOwnState();
    }

    private void SetAfk(bool isAfk, string? reason)
    {
        Bar.AfkReason = isAfk ? reason : null;
        Bar.IsAfk = isAfk;
    }

    private void ToggleCamera()
    {
        Bar.LastWasCamera = true;
        Bar.IsCameraOn = !Bar.IsCameraOn;
        ShowOwnState();
    }

    private void ShowScreen()
    {
        Bar.LastWasCamera = false;
        Bar.IsScreenShareOn = Screen.IsOn;
        ShowOwnState();
    }

    private void ShowOwnState()
    {
        Bar.IsSoundOn = !_isSoundMuted && !Bar.IsAfk;
        Bar.IsMicrophoneOn = !_isMicrophoneMuted && Bar.IsSoundOn;

        if (_members.Peers.FirstOrDefault(peer => peer.IsCurrentUser) is not { } own)
            return;

        // Gives our row its own menu
        own.SetSessionControls(Bar);
        own.UpdateAfk(Bar.IsAfk, Bar.AfkReason);
        own.UpdateSoundMuted(!Bar.IsSoundOn);
        own.UpdateMicrophoneMuted(!Bar.IsMicrophoneOn);
        own.UpdateScreenShare(Bar.IsScreenShareOn);
        own.UpdateCamera(Bar.IsCameraOn);
    }
}
