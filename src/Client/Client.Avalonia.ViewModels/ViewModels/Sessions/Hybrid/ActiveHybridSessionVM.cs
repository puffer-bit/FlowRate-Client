using System;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using Client.Application.Coordinator;
using Client.Application.Events;
using Client.Application.Ports;
using Client.Application.Sessions.Hybrid;
using Client.Application.Sounds;
using Client.Core.Coordinator;
using Client.Core.Sessions.Hybrid;
using Client.ViewModels.Dialogs;
using Client.ViewModels.Main;
using Client.ViewModels.Sessions.Hybrid.Events;
using Microsoft.Extensions.Logging;
using Client.Services;
using ReactiveUI;

using Result = Client.ViewModels.Dialogs.Result;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// The hybrid session we're in. This class only puts the session together: it creates the parts, connects them
/// to each other and to the session's event bus, then makes the status bar from them and keeps it showing their state.
/// Everything the session actually does lives in the parts, and none of them knows the status bar.
/// </summary>
public sealed class ActiveHybridSessionVM : ReactiveObject, IMainWindowContentVM
{
    private readonly CompositeDisposable _disposables = new();
    private readonly ICoordinatorSession _coordinator;
    private readonly ISoundService _sounds;
    private readonly PeerStatsService _peerStats;
    private readonly IScreenCastClient? _screenCastClient;
    private readonly ScreenAwakeSession? _screenAwake;

    // Held for the whole session: App Nap would mute a hidden, idle client both ways
    private readonly IDisposable? _processActivity;

    // Joins, and keeps our media the way the user asked for it over reconnects, the host's approval
    // and changes of the session's media settings
    private readonly HybridSessionConnection _connection;

    // Everything from outside, except the per-frame video events, comes in through here on the UI thread
    private readonly HybridSessionEventSource _events;

    public HybridSessionContext Context { get; }
    public HybridSessionStatusBarVM StatusBar { get; }
    public HybridPopUpsVM PopUps { get; }
    public HybridPeersVM Peers { get; }
    public HybridWatchVM Watch { get; }
    public HybridVoiceVM Voice { get; }
    public HybridMyScreenVM MyScreen { get; }
    public HybridMyCameraVM MyCamera { get; }
    public HybridLifecycleVM Lifecycle { get; }
    public HybridCallVM Call { get; }

    public HybridSessionModel Model => Context.Model;
    public HybridBroadcastGate Gate { get; }

    public bool IsUserListVisible
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>Set before the session is closed when something else is heard instead of the leave sound.</summary>
    public bool IsLeaveSoundSkipped { get; set; }

    public ReactiveCommand<RxVoid, RxVoid> ToggleFullscreenCommand { get; }
    public ReactiveCommand<bool, RxVoid> ToggleUserListCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> CloseCommand { get; }

    public Interaction<MessageBoxVM, Result> ShowMessageBox => Lifecycle.ShowMessageBox;
    public Interaction<VideoSourceSelectWindowVM, ScreenShareRequest?> SelectSources { get; } = new();

    /// <summary>
    /// The session has to end: the user left it or joining failed.
    /// The owner disposes the view model, which leaves the session on the server.
    /// </summary>
    public event Action<ActiveHybridSessionVM>? Closed;

    /// <summary>
    /// Someone moved us into another session. The server has already taken us out of this one and keeps a place
    /// for us there, which whoever holds the session joins instead of us.
    /// </summary>
    public event Action<ActiveHybridSessionVM, PeerMovedOutEvent>? MovedOut;

    public ActiveHybridSessionVM(
        HybridSessionModel hybridSessionModel,
        ICoordinatorSession coordinatorSession,
        HybridSessionServices services,
        ReactiveCommand<RxVoid, RxVoid> toggleFullscreenCommand,
        ReactiveCommand<(int SessionId, int UserId), RxVoid> kickPeerCommand,
        ReactiveCommand<(int SessionId, int UserId, bool IsApproved), RxVoid> admitPeerCommand)
    {
        _coordinator = coordinatorSession;
        _sounds = services.Sounds;
        _peerStats = services.PeerStats;
        _processActivity = services.ProcessActivity?.BeginVoiceActivity();
        _screenCastClient = services.CreateScreenCastClient?.Invoke();

        var currentUser = coordinatorSession.GetCurrentUser();
        Context = new HybridSessionContext(hybridSessionModel, currentUser.Id, currentUser.CoordinatorInstanceId);
        _disposables.Add(Context.WatchProperty(nameof(HybridSessionContext.Model), c => c.Model).Skip(1).Subscribe(_ => this.RaisePropertyChanged(nameof(Model))));

        var session = services.SessionFactory.CreateHybridSession(hybridSessionModel, coordinatorSession);
        _connection = new HybridSessionConnection(coordinatorSession, session, hybridSessionModel,
            services.ConnectionLogger, services.VoiceActivity,
            new HybridSessionConnectionOptions { LeavesOnClose = hybridSessionModel.CallId == null });

        var bus = new HybridSessionBus();
        PopUps = new HybridPopUpsVM(services.Sounds);
        Gate = new HybridBroadcastGate(Context, session, services.MediaCapabilities,
            hasCamera: services.Cameras != null,
            hasScreenCapture: _screenCastClient != null || services.ScreenSources != null);

        ToggleFullscreenCommand = toggleFullscreenCommand;
        ToggleUserListCommand = ReactiveCommand.Create<bool>(isToggled => IsUserListVisible = isToggled);
        CloseCommand = ReactiveCommand.Create(CloseSession);

        // The parts first: none of them knows the status bar, which is made from them below
        var stats = new HybridSessionStatsVM();
        Peers = new HybridPeersVM(Context, coordinatorSession, _connection, services.Sounds, bus,
            services.ConnectionLogger, kickPeerCommand, admitPeerCommand);
        Voice = new HybridVoiceVM(Context, coordinatorSession, session, _connection, PopUps,
            services.Audio, services.Sounds, services.Notifications, services.CoordinatorStates);
        Lifecycle = new HybridLifecycleVM(Context, coordinatorSession, session, _connection, stats, PopUps, bus,
            services.Sounds, services.Notifications, services.PeerStats);
        Call = new HybridCallVM(Context, coordinatorSession, Peers);

        MyScreen = new HybridMyScreenVM(Context, session, _connection, PopUps, Gate, Peers, bus,
            SelectSources, services, _screenCastClient);
        MyCamera = new HybridMyCameraVM(Context, session, _connection, PopUps, Gate, Peers,
            SelectSources, services);

        Watch = new HybridWatchVM(Context, session, _connection, MyScreen, MyCamera, Peers, PopUps, services.Sounds,
            services.Playback, services.ScreenWatch, services.MediaCapabilities);

        if (services.ScreenAwake is { } screenAwake)
        {
            _screenAwake = new ScreenAwakeSession(Watch.Streams, screenAwake);
            _disposables.Add(Context.WatchProperty(nameof(HybridSessionContext.IsTransportConnected), c => c.IsTransportConnected)
                .Subscribe(_screenAwake.SetConnected));
            _disposables.Add(MyScreen.WatchProperty(nameof(MyScreen.IsSharing), part => part.IsSharing)
                .Subscribe(_screenAwake.SetSharing));
        }

        StatusBar = CreateStatusBar(hybridSessionModel, services, stats);
        BindStatusBar();

        Lifecycle.CloseRequested += CloseSession;
        Lifecycle.MovedOut += moved => MovedOut?.Invoke(this, moved);

        // A running picture can always be stopped, so the gate needs to know what is being sent
        _disposables.Add(MyScreen.WatchProperty(nameof(MyScreen.IsOn), part => part.IsOn)
            .CombineLatest(MyCamera.WatchProperty(nameof(MyCamera.IsOn), part => part.IsOn))
            .Subscribe(state => Gate.SetBroadcastState(state.First, state.Second)));

        // The order matters: the lifecycle updates the model and the transport state first, the peers come before
        // their tiles, and the tiles appear before our voice starts. The bar goes last, after the gate's texts
        var logger = services.ConnectionLogger;
        bus.Connect(new EventBus([Lifecycle, Peers, Watch, Gate, Voice, MyScreen, MyCamera, StatusBar], (exception, eventType, _) =>
            logger?.LogError(exception, "Handling {EventType} in session {SessionId} failed.", eventType.Name, Model.Id)));
        _events = new HybridSessionEventSource(hybridSessionModel.Id, bus, coordinatorSession, session, _connection,
            services.Audio, services.VoiceActivity, services.ScreenWatch, services.Playback, _screenCastClient);

        _ = Lifecycle.JoinAsync();
    }

    /// <summary>
    /// The voice may go on without the server, which keeps our place for a while: the session stays open through a
    /// lost connection and returns by itself.
    /// </summary>
    public bool OutlivesConnection => !Context.IsClosed && Lifecycle.IsJoined && _connection.Session.IsResumable;

    /// <summary>The connection to the server is lost, or we have not returned to our place since.</summary>
    public bool IsServerAway => Context.IsServerAway;

    /// <summary>Takes the session as the server has it after it was away.</summary>
    public void UpdateModel(HybridSessionModel model) => _events.UpdateModel(model);

    public void CloseSession()
    {
        if (!Context.IsClosed)
            Closed?.Invoke(this);
    }

    public void Dispose()
    {
        if (Context.IsClosed)
            return;

        Context.IsClosed = true;
        _screenAwake?.Dispose();
        _processActivity?.Dispose();

        Call.Dispose();
        _events.Dispose();
        Voice.Dispose();
        Watch.Dispose();
        _peerStats.Clear(Model.Id);

        // Not when the call already let us go: kicked, ended or taken over by another device
        if (Model.CallId is { } callId && _coordinator.CurrentCall?.CallId == callId)
            _ = _coordinator.ChangeChatCall(Model.Id, callId, Shared.Models.DataTransferObjects.ChatCallAction.Leave);
        // The server keeps our place in the call meanwhile, so it has to learn that we gave it up
        else if (Model.CallId != null && IsServerAway && Lifecycle.State != HybridSessionState.Failed)
            _ = _coordinator.LeaveSession(Model.Id);
        if (Lifecycle.IsJoined && !IsLeaveSoundSkipped)
            _sounds.Play(SoundEvent.Leave);

        // Takes the transport down, then leaves the session, unless the server already took us out
        // or it's a call, which is left through the call
        _ = _connection.DisposeAsync().AsTask();
        _disposables.Dispose();

        MyScreen.Dispose();
        _screenCastClient?.Dispose();
    }

    private HybridSessionStatusBarVM CreateStatusBar(HybridSessionModel model, HybridSessionServices services,
        HybridSessionStatsVM stats)
    {
        // Every command belongs to the part whose method it runs; the bar only gets them
        return new HybridSessionStatusBarVM(model.Name, stats, Voice.ToggleAfkCommand)
        {
            ToggleScreenShareCommand = MyScreen.ToggleCommand,
            ChangeScreenShareCommand = MyScreen.ChangeCommand,
            ToggleCameraCommand = MyCamera.ToggleCommand,
            SwitchCameraCommand = MyCamera.SwitchCommand,
            ToggleMicrophoneCommand = Voice.ToggleMicrophoneCommand,
            ToggleSoundCommand = Voice.ToggleSoundCommand,
            StopWatchingExpandedCommand = Watch.StopWatchingExpandedCommand,
            ToggleUserListCommand = ToggleUserListCommand,
            ToggleFullscreenCommand = ToggleFullscreenCommand,
            CloseCommand = CloseCommand,
            SessionId = model.Id,
            CanUseCamera = services.Cameras != null,
            MicrophoneMenu = new AudioDeviceMenuVM(services.Audio, isOutput: false),
            OutputMenu = new AudioDeviceMenuVM(services.Audio, isOutput: true)
        };
    }

    // The bar shows what the parts hold. Each line copies one value, now and on every change
    private void BindStatusBar()
    {
        var bar = StatusBar;

        void Bind<TPart, TValue>(TPart part, string property, Func<TPart, TValue> read, Action<TValue> write)
            where TPart : class, System.ComponentModel.INotifyPropertyChanged =>
            _disposables.Add(part.WatchProperty(property, read).Subscribe(write));

        Bind(Lifecycle, nameof(Lifecycle.State), part => part.State, state =>
        {
            if (state is { } known)
                bar.ChangeStatus(known);
        });
        Bind(Context, nameof(Context.IsServerAway), part => part.IsServerAway, value => bar.IsServerAway = value);
        Bind(Context, nameof(Context.CanSpeak), part => part.CanSpeak, value => bar.CanSpeak = value);
        _disposables.Add(Context.WatchProperty(nameof(Context.Model), part => part.Model).Skip(1)
            .Subscribe(model => bar.Rename(model.Name)));
        Bind(Call, nameof(Call.StatusText), part => part.StatusText, value => bar.CallStatusText = value);
        Bind(Peers, nameof(Peers.IsSpeaking), part => part.IsSpeaking, value => bar.IsSpeaking = value);

        Bind(Voice, nameof(Voice.IsMicrophoneOn), part => part.IsMicrophoneOn, value => bar.IsMicrophoneOn = value);
        Bind(Voice, nameof(Voice.IsSoundOn), part => part.IsSoundOn, value => bar.IsSoundOn = value);
        Bind(Voice, nameof(Voice.IsAfk), part => part.IsAfk, value => bar.IsAfk = value);
        Bind(Voice, nameof(Voice.AfkReason), part => part.AfkReason, value =>
        {
            bar.AfkReason = value;

            // Next time the user goes away, the last reason is offered again
            if (value != null)
                bar.AfkReasonDraft = value;
        });
        Bind(Voice, nameof(Voice.IsPushToTalkEnabled), part => part.IsPushToTalkEnabled, value => bar.IsPushToTalkEnabled = value);
        Bind(Voice, nameof(Voice.IsMutedMicrophoneWarningEnabled), part => part.IsMutedMicrophoneWarningEnabled,
            value => bar.IsMutedMicrophoneWarningEnabled = value);
        Bind(Voice, nameof(Voice.IsPushToTalkWarningEnabled), part => part.IsPushToTalkWarningEnabled,
            value => bar.IsPushToTalkWarningEnabled = value);
        Bind(Voice, nameof(Voice.IsMutedSpeechDetected), part => part.IsMutedSpeechDetected,
            value => bar.IsMutedSpeechDetected = value);

        Bind(MyScreen, nameof(MyScreen.IsOn), part => part.IsOn, value => bar.IsScreenShareOn = value);
        Bind(MyCamera, nameof(MyCamera.IsOn), part => part.IsOn, value => bar.IsCameraOn = value);
        Bind(Gate, nameof(Gate.LastWasCamera), part => part.LastWasCamera, value => bar.LastWasCamera = value);
        Bind(Gate, nameof(Gate.IsBusy), part => part.IsBusy, value => bar.IsBroadcastBusy = value);
        Bind(Gate, nameof(Gate.ScreenBlockText), part => part.ScreenBlockText, value => bar.ScreenBlockText = value);
        Bind(Gate, nameof(Gate.CameraBlockText), part => part.CameraBlockText, value => bar.CameraBlockText = value);
        Bind(Watch, nameof(Watch.ExpandedStream), part => part.ExpandedStream, value => bar.ExpandedStream = value);
    }
}
