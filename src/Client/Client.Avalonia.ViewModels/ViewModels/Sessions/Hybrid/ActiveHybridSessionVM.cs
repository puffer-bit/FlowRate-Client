using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Application.Coordinator;
using Client.Application.Coordinator.Users;
using Client.Application.Ports;
using Client.Application.Ports.Repositories;
using Client.Application.Sessions.Hybrid;
using Client.Application.Settings;
using Client.Application.Sounds;
using Client.Avalonia.Localization;
using Client.Core.Coordinator;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Client.Core.Users;
using Client.Services;
using Client.Tools.AppInfo;
using Client.ViewModels.Dialogs;
using Client.ViewModels.Main;
using Client.ViewModels.Notifications;
using ReactiveUI;
using Shared.Enums;

using Result = Client.ViewModels.Dialogs.Result;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Hybrid;

public partial class ActiveHybridSessionVM : ReactiveObject, IMainWindowContentVM
{
    public HybridSessionModel Model
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool IsUserListVisible
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    private bool IsClosed { get; set; }
    private readonly ScreenAwakeSession? _screenAwake;
    // Held for the whole session: App Nap would mute a hidden, idle client both ways
    private readonly IDisposable? _processActivity;
    private DispatcherTimer? _callDurationTimer;
    private void UpdateCallDuration()
    {
        if (IsTransportConnected && Model.CallId != null && Model.CallStartedAt == null)
            StatusBar.ShortStatusText = Client.Avalonia.Localization.Strings.Get("calls.waiting");
        else if (IsTransportConnected && Model.CallStartedAt is { } started)
        {
            var elapsed = DateTimeOffset.UtcNow - started;
            if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
            StatusBar.ShortStatusText = elapsed.ToString(elapsed.TotalHours >= 1 ? @"h\:mm\:ss" : @"mm\:ss");
        }
    }

    /// <summary>
    /// The WebRTC transport is up, so tracks can be sent.
    /// </summary>
    public bool IsTransportConnected
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The server let the current user in: the session needs no approval, the user hosts it or the host approved.
    /// Until then nothing is sent or received.
    /// </summary>
    public bool IsAdmitted
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The roles of the current user let it send voice in the session.</summary>
    public bool CanSpeak
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The roles of the current user let it share the screen in the session.</summary>
    public bool CanShareVideo
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public HybridSessionStatusBarVM StatusBar { get; set; }

    public HybridSessionParticipantsListVM ParticipantsListVM { get; set; }
    public ObservableCollection<NotificationPopUpVM> NotificationsListViewModel { get; } = new();
    public HybridSessionBitmapFlyoutVM BitmapFlyoutVM { get; set; }

    public Interaction<MessageBoxVM, Result> ShowMessageBox { get; }
    public Interaction<VideoSourceSelectWindowVM, ScreenShareRequest?> SelectSources { get; set; }
    public ReactiveCommand<RxVoid, RxVoid> ToggleFullscreenCommand { get; }
    public ReactiveCommand<bool, RxVoid> ToggleUserListCommand { get; }

    /// <summary>
    /// The screens shown in the session, one per user who shows one. None is watched until asked for.
    /// </summary>
    public ObservableCollection<ScreenStreamVM> ScreenStreams { get; } = new();

    /// <summary>
    /// The session has to end: the user left it or joining failed.
    /// The owner disposes the view model, which leaves the session on the server.
    /// </summary>
    public event Action<ActiveHybridSessionVM>? Closed;

    /// <summary>
    /// Someone moved us into another session. The server has already taken us out of this one and keeps a place
    /// for us there, which whoever holds the session joins in its stead.
    /// </summary>
    public event Action<ActiveHybridSessionVM, PeerMovedOutEvent>? MovedOut;

    private readonly CompositeDisposable _disposables = new();
    private readonly EventSubscriptions _subscriptions = new();

    private readonly ICoordinatorSession _coordinatorSession;
    private readonly IScreenCastClient? _screenCastClient;
    private readonly IAudioPlayerService _audioPlayerService;
    private readonly IAudioService _audioService;
    private readonly ISoundService _sounds;
    private readonly INotificationService _notifications;
    private readonly IVoiceActivityService _voiceActivity;
    private readonly IScreenWatchService _screenWatch;
    private readonly PeerStatsService _peerStats;
    private readonly IPeerPlaybackService _playbackService;
    private readonly IScreenSourceProvider? _screenSourceProvider;
    private readonly IAudioAppProvider? _audioApps;
    private readonly IMediaCapabilities _mediaCapabilities;
    private readonly IScreenShareSettingsRepository _screenShareSettings;
    private readonly IDismissedPromptsRepository _dismissedPrompts;
    private readonly ICoordinatorStateRepository _coordinatorStates;
    private IHybridSession _hybridSession;

    // Joins, and keeps our media the way the user asked for it over reconnects, the approval of the host and changes
    // of the media settings of the session; this view model only shows it
    private readonly HybridSessionConnection _connection;
    private readonly ScreenShareAudience _screenAudience;

    // Set once the server has let us in, so disposing knows there is a session to leave
    private bool _isJoined;

    /// <summary>Set before the session is closed when something else is heard instead of the leave sound.</summary>
    public bool IsLeaveSoundSkipped { get; set; }

    public ActiveHybridSessionVM(
        HybridSessionModel hybridSessionModel,
        ICoordinatorSession coordinatorSession,
        HybridSessionServices services,
        ReactiveCommand<RxVoid, RxVoid> toggleFullscreenCommand,
        ReactiveCommand<(int SessionId, int UserId), RxVoid> kickPeerCommand,
        ReactiveCommand<(int SessionId, int UserId, bool IsApproved), RxVoid> admitPeerCommand)
    {
        if (services.ScreenAwake is { } screenAwake)
            _screenAwake = new ScreenAwakeSession(ScreenStreams, screenAwake);
        _processActivity = services.ProcessActivity?.BeginVoiceActivity();
        _coordinatorStates = services.CoordinatorStates;
        _mediaCapabilities = services.MediaCapabilities;
        _screenShareSettings = services.ScreenShareSettings;
        _cameras = services.Cameras;
        _cameraPreferences = services.CameraPreferences;
        _encoderRuns = services.EncoderRuns;
        _dismissedPrompts = services.DismissedPrompts;
        _coordinatorSession = coordinatorSession;
        _audioPlayerService = services.AudioPlayer;
        _audioService = services.Audio;
        _sounds = services.Sounds;
        _notifications = services.Notifications;

        // An error or a warning of the session is heard as well as seen, wherever it is reported from
        NotificationsListViewModel.CollectionChanged += (_, e) =>
        {
            if (e.NewItems is null)
                return;

            var popUps = e.NewItems.OfType<NotificationPopUpVM>().ToList();
            if (popUps.Any(item => item.Type == NotificationPopUpVM.PopUpType.Error))
                _sounds.Play(SoundEvent.Error);
            else if (popUps.Any(item => item.Type == NotificationPopUpVM.PopUpType.Warning))
                _sounds.Play(SoundEvent.Warning);
        };
        _voiceActivity = services.VoiceActivity;
        _screenWatch = services.ScreenWatch;
        _peerStats = services.PeerStats;
        _playbackService = services.Playback;
        Model = hybridSessionModel;
        _screenAudience = new ScreenShareAudience(Model.Id);
        _screenCastClient = services.CreateScreenCastClient?.Invoke();
        _screenSourceProvider = services.ScreenSources;
        _audioApps = services.AudioApps;

        var hybridSession = _hybridSession = services.SessionFactory.CreateHybridSession(Model, _coordinatorSession);
        var connection = _connection = new HybridSessionConnection(coordinatorSession, hybridSession, Model,
            services.ConnectionLogger, _voiceActivity,
            new HybridSessionConnectionOptions { LeavesOnClose = Model.CallId == null });
        _subscriptions
            .Add(() => coordinatorSession.HybridSessionUpdated += OnScreenViewerChanged,
                () => coordinatorSession.HybridSessionUpdated -= OnScreenViewerChanged)
            .Add(() => _audioService.SettingsChanged += OnAudioSettingsChanged, () => _audioService.SettingsChanged -= OnAudioSettingsChanged)
            .Add(() => _voiceActivity.Changed += OnSpeakingChanged, () => _voiceActivity.Changed -= OnSpeakingChanged)
            .Add(() => hybridSession.CameraChanged += OnCameraChanged, () => hybridSession.CameraChanged -= OnCameraChanged)
            .Add(() => hybridSession.ScreenShareRestarting += OnScreenShareRestarting,
                () => hybridSession.ScreenShareRestarting -= OnScreenShareRestarting)
            .Add(() => hybridSession.ScreenShareChanged += OnScreenShareChanged,
                () => hybridSession.ScreenShareChanged -= OnScreenShareChanged)
            .Add(() => hybridSession.ScreenWatchChanged += OnScreenWatchChanged,
                () => hybridSession.ScreenWatchChanged -= OnScreenWatchChanged)
            .Add(() => hybridSession.VideoFrameReady += OnVideoFrame, () => hybridSession.VideoFrameReady -= OnVideoFrame)
            .Add(() => hybridSession.VideoSurfaceChanged += OnVideoSurface,
                () => hybridSession.VideoSurfaceChanged -= OnVideoSurface)
            .Add(() => hybridSession.VideoDecodingChanged += OnVideoDecoding,
                () => hybridSession.VideoDecodingChanged -= OnVideoDecoding)
            .Add(() => hybridSession.StatsSampled += OnStatsSampled, () => hybridSession.StatsSampled -= OnStatsSampled)
            .Add(() => hybridSession.PerfSampled += OnPerfSampled, () => hybridSession.PerfSampled -= OnPerfSampled)
            .Add(() => hybridSession.MutedSpeakingChanged += OnMutedSpeakingChanged,
                () => hybridSession.MutedSpeakingChanged -= OnMutedSpeakingChanged)
            .Add(() => _screenWatch.Requested += OnScreenWatchRequested, () => _screenWatch.Requested -= OnScreenWatchRequested)
            .Add(() => _screenWatch.CameraRequested += OnCameraWatchRequested,
                () => _screenWatch.CameraRequested -= OnCameraWatchRequested)
            .Add(() => _playbackService.Changed += OnPlaybackChanged, () => _playbackService.Changed -= OnPlaybackChanged)
            .Add(() => coordinatorSession.HybridSessionReconfigured += OnSessionReconfigured,
                () => coordinatorSession.HybridSessionReconfigured -= OnSessionReconfigured)
            // Subscribed before the transport connects, so that an early failure is not lost
            .Add(() => hybridSession.StateChanged += OnSessionStateChanged,
                () => hybridSession.StateChanged -= OnSessionStateChanged)
            .Add(() => hybridSession.ErrorOccurred += OnSessionError, () => hybridSession.ErrorOccurred -= OnSessionError)
            .Add(() => connection.MediaFailed += OnMediaFailed, () => connection.MediaFailed -= OnMediaFailed)
            .Add(() => connection.MediaApplied += OnMediaApplied, () => connection.MediaApplied -= OnMediaApplied);

        if (_screenCastClient is { } screenCastClient)
            _subscriptions.Add(() => screenCastClient.Closed += OnScreenCastClosed, () => screenCastClient.Closed -= OnScreenCastClosed);

        ShowMessageBox = new Interaction<MessageBoxVM, Result>();
        SelectSources = new Interaction<VideoSourceSelectWindowVM, ScreenShareRequest?>();

        ToggleFullscreenCommand = toggleFullscreenCommand;
        ToggleUserListCommand = ReactiveCommand.Create<bool>(ToggleUserList);

        var canShareVideo = this.WatchProperties(nameof(IsTransportConnected), nameof(IsAdmitted), nameof(CanShareVideo))
            .Select(vm => vm.IsTransportConnected && vm.IsAdmitted && vm.CanShareVideo);

        StatusBar = new HybridSessionStatusBarVM(
            hybridSessionModel.Name,
            ToggleUserListCommand,
            toggleFullscreenCommand,
            ReactiveCommand.Create(CloseSession),
            ReactiveCommand.CreateFromTask(ToggleMicrophone,
                this.WatchProperties(nameof(IsTransportConnected), nameof(IsAdmitted), nameof(CanSpeak))
                    .Select(vm => vm.IsTransportConnected && vm.IsAdmitted && vm.CanSpeak)),
            ReactiveCommand.CreateFromTask(ToggleSound,
                this.WatchProperty(nameof(IsTransportConnected), vm => vm.IsTransportConnected)),
            ReactiveCommand.CreateFromTask(ToggleAfk,
                this.WatchProperty(nameof(IsTransportConnected), vm => vm.IsTransportConnected)),
            ReactiveCommand.CreateFromTask(ToggleScreenShare, canShareVideo.CombineLatest(_canToggleScreen, (allowed, can) => allowed && can)),
            ReactiveCommand.CreateFromTask(ChangeScreenShare, canShareVideo))
        {
            SessionId = hybridSessionModel.Id,
            ToggleBroadcastCommand = ReactiveCommand.CreateFromTask(ToggleBroadcastAsync,
                canShareVideo.CombineLatest(_canToggleBroadcast, (allowed, can) => allowed && can)),
            ToggleCameraCommand = ReactiveCommand.CreateFromTask(ToggleCameraAsync,
                canShareVideo.CombineLatest(_canToggleCamera, (allowed, can) => allowed && can && _cameras != null)),
            SwitchCameraCommand = ReactiveCommand.CreateFromTask(SwitchCameraAsync),
            StopWatchingExpandedCommand = ReactiveCommand.Create(StopWatchingExpanded),
            CanUseCamera = _cameras != null,
            MicrophoneMenu = new AudioDeviceMenuVM(_audioService, isOutput: false),
            OutputMenu = new AudioDeviceMenuVM(_audioService, isOutput: true)
        };
        ScreenStreams.CollectionChanged += OnScreenStreamsChanged;
        _disposables.Add(StatusBar.WatchProperties(nameof(StatusBar.IsBroadcastBusy), nameof(StatusBar.IsScreenShareOn),
                nameof(StatusBar.IsCameraOn), nameof(StatusBar.LastWasCamera), nameof(StatusBar.ScreenBlockText),
                nameof(StatusBar.CameraBlockText))
            .Subscribe(_ => UpdateBroadcastCommands()));
        _subscriptions.Add(() => Strings.LanguageChanged += UpdateVideoTexts,
            () => Strings.LanguageChanged -= UpdateVideoTexts);
        _subscriptions.Add(() => Client.Core.Settings.VideoSettings.Changed += OnVideoSettingsChanged,
            () => Client.Core.Settings.VideoSettings.Changed -= OnVideoSettingsChanged);
        // Corrected by our own peer as soon as the server reports it
        IsAdmitted = !hybridSessionModel.IsApprovalRequested
                     || _coordinatorSession.Permissions.CanInSession(Permission.ApproveMembers);
        ParticipantsListVM = new HybridSessionParticipantsListVM(_coordinatorSession.GetCurrentUser().Id,
            userId => kickPeerCommand.Execute((Model.Id, userId)).Subscribe(),
            userId => admitPeerCommand.Execute((Model.Id, userId, true)).Subscribe(),
            userId => admitPeerCommand.Execute((Model.Id, userId, false)).Subscribe());
        ApplyAccess(_coordinatorSession.Permissions);
        _subscriptions.Add(() => coordinatorSession.PermissionsChanged += OnPermissionsChanged,
            () => coordinatorSession.PermissionsChanged -= OnPermissionsChanged);
        BitmapFlyoutVM = new HybridSessionBitmapFlyoutVM();

        _disposables.Add(BitmapFlyoutVM.WatchProperty(nameof(HybridSessionBitmapFlyoutVM.Volume), vm => vm.Volume)
            .Subscribe(_audioPlayerService.ChangeVolume));

        if (Model.CallId.HasValue)
        {
            _callDurationTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _callDurationTimer.Tick += (_, _) => UpdateCallDuration();
            _callDurationTimer.Start();
        }
        _ = JoinSession();
    }

    public async Task JoinSession()
    {
        if (IsClosed)
            return;

        // Subscribed before the join, so that a peer joining or connecting before the snapshot of the peers is not
        // lost. Adding a peer twice is ignored by the list.
        var session = _coordinatorSession;
        _subscriptions
            .Add(() => session.HybridSessionPeerJoined += OnPeerJoined, () => session.HybridSessionPeerJoined -= OnPeerJoined)
            .Add(() => session.HybridSessionPeerMicrophoneMuteChanged += HandleMicroState,
                () => session.HybridSessionPeerMicrophoneMuteChanged -= HandleMicroState)
            .Add(() => session.HybridSessionPeerLeft += OnPeerLeft, () => session.HybridSessionPeerLeft -= OnPeerLeft)
            .Add(() => session.HybridSessionPeerStateChanged += OnPeerStateChanged,
                () => session.HybridSessionPeerStateChanged -= OnPeerStateChanged)
            .Add(() => session.UserUpdated += OnUserUpdated, () => session.UserUpdated -= OnUserUpdated)
            .Add(() => session.HybridSessionPeerPoked += OnPoked, () => session.HybridSessionPeerPoked -= OnPoked);

        try
        {
            // Joins, loads the peers and connects the transport, off the UI thread where it counts: the first
            // transport of a run loads the WebRTC plugins while it builds its pipeline
            await _connection.JoinAsync();
        }
        catch (OperationCanceledException)
        {
            // Left before the server answered: the connection undid the join
            return;
        }
        catch (HybridSessionJoinException exception)
        {
            // A rejection is reported by the main window
            if (!IsClosed && !exception.Result.IsRejected)
            {
                var message = exception.Error switch
                {
                    ErrorCode.SFUUnavailable => Strings.Get("hybrid.join.noVoiceServer"),
                    ErrorCode.SessionFull => Strings.Get("hybrid.join.sessionFull"),
                    _ => Strings.Format("hybrid.join.failed", ("code", exception.Result))
                };

                await ShowMessageBox.Handle(new MessageBoxVM(Icon.Error, Buttons.Ok, message,
                    Strings.Get("common.error")));
            }

            CloseSession();
            return;
        }
        catch (TimeoutException)
        {
            if (!IsClosed)
            {
                await ShowMessageBox.Handle(new MessageBoxVM(Icon.Error, Buttons.Ok,
                    Strings.Get("hybrid.join.timedOut"),
                    Strings.Get("common.error")));

                // The server may have let us in after all
                if (Model.CallId == null)
                    _ = _coordinatorSession.LeaveSession(Model.Id);
                CloseSession();
            }

            return;
        }

        if (IsClosed)
            return;

        _isJoined = true;
        _sounds.Play(SoundEvent.Join);

        await LoadPeersAsync();
        await HandleSessionStatus(_hybridSession.State);

        // Left while the peers were loading: disposing has taken the handlers off already
        if (IsClosed)
            return;

        UpdateBroadcastBlocks();
        await RequestMediaAsync();
    }

    /// <summary>
    /// Asks the connection for what the user left on this coordinator: being away, the silenced voices, the voice.
    /// It starts them once the transport is up and the host let us in, and brings them back after every reconnect.
    /// </summary>
    private async Task RequestMediaAsync()
    {
        await RestoreAfkAsync();

        if (!_connection.IsSoundMuted && await _coordinatorStates.IsSoundMutedAsync(CoordinatorInstanceId))
            await SetSoundMutedAsync(true);

        if (!IsClosed)
            await StartVoiceAsync();
    }

    private async Task LoadPeersAsync()
    {
        // Loaded by the connection as it joined
        var peers = _connection.Participants;
        foreach (var userId in _hybridSession.CameraUsers)
            OnCameraChanged(userId, true);
        if (_cameraPreferences != null)
            StatusBar.LastWasCamera = (await _cameraPreferences.GetAsync()).LastWasCamera;
        _screenAudience.LoadSnapshot(peers);

        foreach (var peer in peers)
        {
            ParticipantsListVM.AddPeerToSession(peer);
            if (peer.UserId == _coordinatorSession.GetCurrentUser().Id)
                UpdateAdmission(peer.State);

            // Screens that were shown before we came are known from the peers only
            if (peer.IsScreenShareActive)
                AddScreenStream(peer.UserId);
        }

        var users = await _coordinatorSession.GetUsers(peers.Select(peer => peer.UserId).ToList());

        foreach (var (userId, user) in users)
        {
            ParticipantsListVM.UpdateUserModel(userId, user);
            UpdateScreenStreamName(userId);
        }
        UpdateScreenViewers();
    }

    public void CloseSession()
    {
        if (!IsClosed)
            Closed?.Invoke(this);
    }

    private Task HandleSessionStatus(HybridSessionState state)
    {
        StatusBar.ChangeStatus(state);
        IsTransportConnected = state == HybridSessionState.Connected;
        _screenAwake?.SetConnected(IsTransportConnected);

        // A transport that went down takes the outgoing tracks with it; the connection starts them again on the
        // next one and tells when it is done, see OnMediaApplied
        if (state is HybridSessionState.Failed or HybridSessionState.Disconnected or HybridSessionState.Reconnecting
            or HybridSessionState.WaitingForSfuNode)
        {
            StatusBar.IsMicrophoneOn = false;
            StatusBar.IsScreenShareOn = false;
            StatusBar.IsCameraOn = false;
        }

        return Task.CompletedTask;
    }

    // Raised by the connection on any thread, once our media is in step with what was asked for
    private void OnMediaApplied() => Dispatcher.UIThread.Post(() =>
    {
        if (IsClosed)
            return;

        StatusBar.IsMicrophoneOn = _hybridSession.IsVoiceStarted && !_hybridSession.IsMicrophoneMuted;
        StatusBar.IsScreenShareOn = _screenInput != null && _hybridSession.IsScreenShareStarted;
        StatusBar.IsCameraOn = _cameraInput != null && _hybridSession.IsCameraStarted;
        StatusBar.IsSoundOn = !_connection.IsSoundMuted;
        ShowAfk();
    });

    // Raised by the connection on any thread: asked just now, or brought back after a reconnect. What failed is
    // given up, as the user would otherwise see it come back unasked
    private void OnMediaFailed(HybridMediaKind kind, RequestResult result, string? details) => Dispatcher.UIThread.Post(async () =>
    {
        if (IsClosed)
            return;

        switch (kind)
        {
            case HybridMediaKind.Voice:
                // A rejection is reported by the main window
                if (!result.IsRejected)
                    ShowPopUp(NotificationPopUpVM.PopUpType.Error,
                        Strings.Format("hybrid.microphone.startFailed", ("reason", result)), "MicrophoneStartFailed");
                break;

            case HybridMediaKind.Screen:
                await OnScreenShareFailedAsync(result, details);
                break;

            case HybridMediaKind.Camera:
                _cameraInput = null;
                _cameraSettings = null;
                StatusBar.IsCameraOn = false;
                await _connection.StopCameraAsync();
                if (!result.IsRejected)
                    NotifyBroadcastError(Strings.Format("camera.startFailed", ("reason", details ?? result.ToString())));
                break;
        }
    });

    // The session reports its state and errors from libwebrtc and thread pool threads, so both are
    // marshalled to the UI thread before they touch any view model
    private void OnStatsSampled(TransportStatsSample sample) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (IsClosed)
                return;

            StatusBar.Stats.Add(sample);
            _peerStats.Add(Model.Id, sample);

            var now = TimeSpan.FromMilliseconds(Environment.TickCount64);

            foreach (var stream in ScreenStreams)
                stream.Analyze(sample, !stream.IsCamera && _hybridSession.HasWatchedScreenAudio(stream.UserId), now);
        });

    private void OnPerfSampled(MediaPerfReport report) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (IsClosed)
                return;

            MeasureEncoder(report);
            var now = TimeSpan.FromMilliseconds(Environment.TickCount64);

            foreach (var stream in ScreenStreams)
            {
                stream.PushPerf(report, now);

                if (!stream.IsSelf && stream.ReadFrameStats?.Invoke() is { } frames)
                    _hybridSession.ReportShown(stream.UserId, stream.SourceType, frames);
            }
        });

    private void OnSessionStateChanged(HybridSessionState state) =>
        Dispatcher.UIThread.Post(async () => await HandleSessionStatus(state));

    private void OnSessionError(HybridSessionError error) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (IsClosed) return;
            if (error.Kind == HybridSessionErrorKind.CameraCaptureFailed)
            {
                _cameraInput = null;
                _cameraSettings = null;
                StatusBar.IsCameraOn = false;
            }
            // The session has stopped the share; its source is given back here
            else if (error.Kind == HybridSessionErrorKind.ScreenCaptureFailed && _screenInput != null)
                _ = StopScreenShareAsync();
            ShowPopUp(NotificationPopUpVM.PopUpType.Error, HybridSessionMessages.Get(error), "MediaError");
        });

    private void ShowPopUp(NotificationPopUpVM.PopUpType type, string text, string tag) =>
        NotificationsListViewModel.Add(new NotificationPopUpVM(type, text, NotificationsListViewModel, tag));

    // Coordinator notifications arrive on the socket thread, so they are marshalled to the UI thread
    private void OnPeerJoined(PeerJoinedEvent notification)
    {
        if (notification.SessionId != Model.Id)
            return;

        Dispatcher.UIThread.Post(async () =>
        {
            var peer = notification.Peer;

            // We are announced again after every rejoin, with the admission the server kept
            // A moved peer is heard once its client joins, which announces it again
            if (peer.UserId != _coordinatorSession.GetCurrentUser().Id)
            {
                if (notification.MovedFromSessionId == null)
                    _sounds.Play(SoundEvent.Join);
            }
            else
                UpdateAdmission(peer.State);

            ParticipantsListVM.AddPeerToSession(peer);
            ParticipantsListVM.UpdateUserModel(peer.UserId, await _coordinatorSession.GetUser(peer.UserId));
            UpdateScreenStreamName(peer.UserId);
            UpdateAudienceNotes();
        });
    }

    // Raised on the socket thread
    private void OnSessionReconfigured(HybridSessionModel model)
    {
        // A call session follows its call: the server's model has neither the call nor its name
        if (model.Id != Model.Id || Model.CallId != null)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            var isMediaChanged = model.Media != Model.Media;

            Model = model;
            StatusBar.Rename(model.Name);
            // The host may have changed
            ApplyAccess(_coordinatorSession.Permissions);

            // The connection restarts our tracks for the new settings; the others restart theirs the same way, and
            // the screens that were watched are watched again when they come back
            if (isMediaChanged)
            {
                foreach (var stream in ScreenStreams)
                    UpdateStreamInfo(stream);

                UpdateBroadcastBlocks();
                RememberRestartingScreens([.. _screenStreamsByUser.Keys]);
            }
        });
    }

    // Raised on the transport thread
    private void OnPermissionsChanged(CoordinatorPermissions permissions) =>
        Dispatcher.UIThread.Post(() => ApplyAccess(permissions));

    private void ApplyAccess(CoordinatorPermissions permissions)
    {
        // Members in a chat call speak, send video and share their screen whatever their server roles
        var granted = Model.CallId.HasValue
            ? Permission.ViewSessions | Permission.JoinSessions | Permission.Speak | Permission.ShareVideo
              | Permission.PokeMembers
            : permissions.InSession(Model);
        CanSpeak = granted.HasFlag(Permission.Speak);
        StatusBar.CanSpeak = CanSpeak;
        if (!CanSpeak && _hybridSession.IsVoiceStarted && !_hybridSession.IsMicrophoneMuted)
            _ = SetMicrophoneMutedAsync(true);
        CanShareVideo = granted.HasFlag(Permission.ShareVideo);
        ParticipantsListVM.ApplyAccess(permissions, Model);
    }

    private void OnUserUpdated(UserModel user)
    {
        Dispatcher.UIThread.Post(() =>
        {
            ParticipantsListVM.UpdateUserModel(user.Id, user);
            UpdateScreenStreamName(user.Id);
        });
    }

    private void OnPeerLeft(PeerLeftEvent notification)
    {
        if (notification.SessionId != Model.Id)
            return;

        if (notification.UserId == _coordinatorSession.GetCurrentUser().Id)
        {
            if (notification is PeerKickedEvent kicked)
                Dispatcher.UIThread.Post(() => _ = OnKicked(kicked));
            else if (notification is PeerMovedOutEvent moved)
                Dispatcher.UIThread.Post(() => OnMovedOut(moved));
            else if (notification is PeerRejectedEvent rejected)
                Dispatcher.UIThread.Post(() => _ = OnRejected(rejected));
            else
                Dispatcher.UIThread.Post(() =>
                {
                    _isJoined = false;
                    CloseSession();
                });
            return;
        }

        _sounds.Play(notification is PeerKickedEvent or PeerRejectedEvent or PeerMovedOutEvent
            ? SoundEvent.UserKicked
            : SoundEvent.Leave);

        Dispatcher.UIThread.Post(() =>
        {
            _restartingScreens.Remove(notification.UserId);
            _stoppedRestartingScreens.Remove(notification.UserId);
            RemoveScreenStream(notification.UserId);
            RemoveCameraStream(notification.UserId);
            ParticipantsListVM.RemovePeerFromSession(notification.UserId);
            UpdateAudienceNotes();
        });
    }

    // The server has already taken us out, so the session is closed without leaving it
    private async Task OnKicked(PeerKickedEvent kicked)
    {
        if (IsClosed)
            return;

        _isJoined = false;
        _sounds.Play(SoundEvent.UserKicked);
        CloseSession();

        if (kicked.InitiatorUserId is not { } initiatorId)
        {
            _notifications.Show(NotificationType.Warning, Strings.Get("hybrid.kicked.title"),
                Strings.Format("hybrid.kickedByServer.text", ("session", Model.Name), ("reason", kicked.Reason ?? "")));
            return;
        }

        var initiator = await _coordinatorSession.GetUser(initiatorId);
        _notifications.Show(NotificationType.Warning, Strings.Get("hybrid.kicked.title"),
            Strings.Format("hybrid.kicked.text", ("session", Model.Name),
                ("user", initiator?.Username ?? initiatorId.ToString())));
    }

    // The server has already taken us out, so the session is closed without leaving it and the target is joined
    private void OnMovedOut(PeerMovedOutEvent moved)
    {
        if (IsClosed)
            return;

        _isJoined = false;
        _sounds.Play(SoundEvent.UserKicked);
        MovedOut?.Invoke(this, moved);
        // Nobody joined the target in our stead
        CloseSession();
    }

    // The server took us out while we waited, so the session is closed without leaving it
    private async Task OnRejected(PeerRejectedEvent rejected)
    {
        if (IsClosed)
            return;

        _isJoined = false;
        _sounds.Play(SoundEvent.UserKicked);
        CloseSession();

        var initiator = rejected.InitiatorUserId is { } initiatorId
            ? (await _coordinatorSession.GetUser(initiatorId))?.Username ?? initiatorId.ToString()
            : "";
        _notifications.Show(NotificationType.Warning, Strings.Get("hybrid.rejected.title"),
            Strings.Format("hybrid.rejected.text", ("session", Model.Name), ("user", initiator)));
    }

    private void OnPeerStateChanged(PeerStateChangedEvent notification)
    {
        if (notification.SessionId != Model.Id)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            ParticipantsListVM.UpdatePeerStatus(notification.UserId, notification.State);
            if (notification.UserId == _coordinatorSession.GetCurrentUser().Id)
                UpdateAdmission(notification.State);
        });
    }

    // The connection starts the media once the host lets us in
    private void UpdateAdmission(HybridSessionPeerState state) =>
        IsAdmitted = state != HybridSessionPeerState.WaitingForApprove;

    // Raised on a timer thread of the transport
    private void OnSpeakingChanged(int sessionId, int userId, bool isSpeaking)
    {
        if (sessionId != Model.Id)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            ParticipantsListVM.UpdateSpeaking(userId, isSpeaking);
            if (userId == _coordinatorSession.GetCurrentUser().Id)
                StatusBar.IsSpeaking = isSpeaking;
        });
    }

    private void ToggleUserList(bool isToggled)
    {
        IsUserListVisible = isToggled;
    }

    public void Dispose()
    {
        if (IsClosed)
            return;
        IsClosed = true;
        _screenAwake?.Dispose();
        _processActivity?.Dispose();

        _callDurationTimer?.Stop();
        _subscriptions.Dispose();
        StatusBar.IsMutedSpeechDetected = false;
        _peerStats.Clear(Model.Id);
        foreach (var stream in ScreenStreams)
            ForgetWatchBlock(stream.UserId, stream.SourceType);

        // Not when the call already let us go: kicked, ended or taken over by another device
        if (Model.CallId is { } callId && _coordinatorSession.CurrentCall?.CallId == callId)
            _ = _coordinatorSession.ChangeChatCall(Model.Id, callId,
                Shared.Models.DataTransferObjects.ChatCallAction.Leave);
        if (_isJoined && !IsLeaveSoundSkipped)
            _sounds.Play(SoundEvent.Leave);

        // Takes the transport down, then leaves the session unless the server took us out already or it is a call,
        // which is left through the call
        _ = _connection.DisposeAsync().AsTask();
        _disposables.Dispose();

        if (_screenInput is PipeWireVideoInput pipeWire)
            pipeWire.Remote.Dispose();

        FinishEncoderRun();
        _screenInput = null;
        _screenSettings = null;
        _screenAudioInput = null;
        _screenCastClient?.Dispose();
    }
}
