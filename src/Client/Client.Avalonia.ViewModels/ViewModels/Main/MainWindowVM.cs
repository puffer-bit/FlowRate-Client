using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Application.Chat;
using Client.Application.Links;
using Client.Application.Coordinator;
using Client.Application.Coordinator.Users;
using Client.Application.Push;
using Client.Application.Ports.Repositories;
using Client.Application.Sessions.Hybrid;
using Client.Application.Settings;
using Client.Avalonia.Localization;
using Client.Avalonia.Styles.Animation;
using Client.Core.Coordinator;
using Client.Core.Push;
using Client.Core.Sessions;
using Client.Core.Sessions.Hybrid;
using Client.Core.Settings;
using Client.Core.Users;
using Client.Services;
using Client.Tools.AppInfo;
using Client.ViewModels.People;
using Client.ViewModels.Connections;
using Client.ViewModels.Dialogs;
using Client.ViewModels.Notifications;
using Client.ViewModels.Profile;
using Client.ViewModels.ServerSettings;
using Client.ViewModels.Sessions;
using Client.ViewModels.Sessions.Chat;
using Client.ViewModels.Sessions.Create;
using Client.ViewModels.Sessions.Forward;
using Client.ViewModels.Sessions.Hybrid;
using Client.ViewModels.Sessions.List;
using Client.ViewModels.Sessions.Permissions;
using Client.ViewModels.Settings;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using Shared.Permissions;

using Result = Client.ViewModels.Dialogs.Result;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Main;

/// <summary>
/// The main window: the connection to one coordinator, the list of its sessions and the session
/// shown. The connection itself is handled in MainWindowVM.Connection.cs.
/// </summary>
public sealed partial class MainWindowVM : ReactiveObject
{
    public StatusLineVM StatusLine { get; } = new();

    /// <summary>The connection to the server, for the flyout of the status bar.</summary>
    public ConnectionInfoVM ConnectionInfo { get; } = new();

    public IMainWindowContentVM? CurrentContent
    {
        get;
        private set
        {
            var previous = field;
            this.RaiseAndSetIfChanged(ref field, value);
            UpdateChatOnScreen();

            // A session left for another page may take its stream along into picture in picture
            if (ReferenceEquals(previous, value))
                return;

            (previous as ActiveHybridSessionVM)?.Watch.SetPageShown(false);
            (value as ActiveHybridSessionVM)?.Watch.SetPageShown(true);
        }
    }

    /// <summary>
    /// Set by the platform: the window has the focus, or on Android the application is in front.
    /// Only then is the shown chat read.
    /// </summary>
    public bool IsWindowActive
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            UpdateChatOnScreen();
        }
    } = true;

    /// <summary>
    /// The unread counts of the chats of the connection, shared by the list and the open chats.
    /// </summary>
    public ChatReadTracker ChatReads { get; }

    // The chat last told that it is on screen
    private ActiveChatSessionVM? _chatOnScreen;

    private void UpdateChatOnScreen()
    {
        var chat = IsWindowActive ? CurrentContent as ActiveChatSessionVM : null;
        if (_chatOnScreen != null && _chatOnScreen != chat)
            _chatOnScreen.IsOnScreen = false;

        _chatOnScreen = chat;
        if (chat != null)
            chat.IsOnScreen = true;
    }

    /// <summary>
    /// Sessions of the current connection; null while not connected.
    /// </summary>
    public OpenedSessions? OpenedSessions
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The hybrid session we are in, shown or not. The window answers its dialogs, so that they
    /// open whatever the content is.
    /// </summary>
    public ActiveHybridSessionVM? HybridSession
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public SessionsListVM SessionsList { get; }

    /// <summary>
    /// What the corner of the window lists.
    /// </summary>
    public NotificationCenterVM Notifications { get; }

    /// <summary>Not a release: the status bar starts with a mark of a dev build, otherwise of a release one.</summary>
    public bool IsDevBuild { get; } = AppInformation.IsDevBuild();

    /// <summary>The mark of a build opens the About tab of the settings, by its link.</summary>
    public ReactiveCommand<RxVoid, RxVoid> OpenAboutCommand { get; }

    /// <summary>The version with its build and commit, for the mark of a build.</summary>
    public string BuildVersion { get; } = AppInformation.GetClientBuildVersion();

    /// <summary>The uploads, downloads and compressions in progress, for the status bar.</summary>
    public Client.ViewModels.Tasks.TasksVM Tasks { get; }
    private readonly Client.Application.Tasks.ITaskTracker _taskTracker;

    /// <summary>What the current user may do on the server, after their roles.</summary>
    public AccessVM Access { get; } = new();

    public ServerTitleVM ServerTitle { get; }

    public UserCardVM UserCard { get; }

    /// <summary>The updater menu of the top bar.</summary>
    public UpdaterVM? Updater { get; }

    public bool CanUpdate => Client.Core.ApplicationRuntime.SupportsUpdates;

    public bool IsConnected
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool IsInitialized
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The shown session takes the whole screen: the window shows nothing of its own around it.
    /// Set from both sides: by the fullscreen command, and by the view when fullscreen is left
    /// by means of the system.
    /// </summary>
    public bool IsContentFullScreen
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(MenuVisibility));
        }
    }

    /// <summary>The server the startup connects to, shown in bold inside <see cref="StartupStage"/>.</summary>
    public string? StartupServerName
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>What the startup screen says the application is busy with, until it is initialized.</summary>
    public string? StartupStage
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The startup screen is in the window: it stays there through its fade out after the start, and
    /// for good when the start failed.
    /// </summary>
    public bool IsStartupScreenShown
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = true;

    /// <summary>The startup screen fades out: the content under it is ready to be seen.</summary>
    public bool IsStartupScreenLeaving
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool IsDevelopmentWarningShown
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool DoNotShowDevelopmentWarning { get; set; }

    public bool IsDevelopmentWarningLeaving
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    private TaskCompletionSource<bool>? _developmentWarningAnswer;
    public void ContinueStartup() => _developmentWarningAnswer?.TrySetResult(true);

    /// <summary>The version in the corner of the startup screen.</summary>
    public string Version { get; } = AppInformation.GetClientVersion();

    /// <summary>The release of the system as it names itself, with the distribution on Linux.</summary>
    public string SystemName { get; } = System.Runtime.InteropServices.RuntimeInformation.OSDescription;

    public string SystemArchitecture { get; } =
        System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();

    public string? SystemIconKey => CurrentPlatform.IconKey;

    // The content is laid out from the start under the startup screen, not at its end
    public bool MenuVisibility => !IsContentFullScreen;

    public UserModel? User
    {
        get;
        private set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            // Our own speech is told apart from the others' by the user we are
            _attenuation?.SetCurrentUser(value?.Id);
        }
    }

    /// <summary>
    /// Round trip to the server shown in the status bar; null hides it.
    /// </summary>
    public TimeSpan? ServerRoundTrip
    {
        get;
        private set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            ConnectionInfo.RoundTrip = value;
        }
    }

    // UI Interactions
    public Interaction<SettingsWindowVM, RxVoid> ShowSettings { get; } = new();
    public Interaction<ServerSettingsVM, RxVoid> ShowServerSettings { get; } = new();
    public Interaction<ConnectWindowVM, ICoordinatorSession?> ShowConnectWindow { get; } = new();
    public Interaction<MessageBoxVM, Result> ShowMessageBox { get; } = new();
    public Interaction<RxVoid, RxVoid> RestartWithoutMedia { get; } = new();
    public Interaction<DatabasePasswordVM, bool> AskDatabasePassword { get; } = new();
    public Interaction<CreateSessionWindowVM, RxVoid> ShowCreateSessionWindow { get; } = new();
    public Interaction<ForwardMessageVM, RxVoid> ShowForwardWindow { get; } = new();
    public Interaction<EditProfileWindowVM, RxVoid> ShowEditProfileWindow { get; } = new();
    public Interaction<UserProfileWindowVM, RxVoid> ShowUserProfileWindow { get; } = new();
    public Interaction<AccountSecurityVM, RxVoid> ShowAccountSecurityWindow { get; } = new();

    /// <summary>Asks for the account password or a one-time code when a login or a reconnect needs them.</summary>
    public Interaction<LoginPromptVM, LoginAnswer?> AskLogin { get; } = new();
    public Interaction<ChatSessionSettingsWindowVM, RxVoid> ShowChatSessionSettingsWindow { get; } = new();
    public Interaction<HybridSessionSettingsWindowVM, RxVoid> ShowHybridSessionSettingsWindow { get; } = new();
    public Interaction<SessionPermissionsWindowVM, RxVoid> ShowSessionPermissionsWindow { get; } = new();

    // Reactive Commands
    public ReactiveCommand<RxVoid, RxVoid> OpenSettingsCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> OpenServerSettingsCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> ConnectCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> DisconnectCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> CreateSessionCommand { get; }

    /// <summary>A direct chat or a group, whatever list the side panel shows.</summary>
    public ReactiveCommand<RxVoid, RxVoid> CreatePrivateChatCommand { get; }

    /// <summary>The contacts and the blocked users, from the menu of the server.</summary>
    public ReactiveCommand<RxVoid, RxVoid> OpenContactsCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> OpenReportsCommand { get; }
    public Interaction<ContactsVM, RxVoid> ShowContactsWindow { get; } = new();
    private ContactsVM? _contacts;
    public ReactiveCommand<RxVoid, RxVoid> ToggleFullscreenCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> ShowHybridSessionCommand { get; }

    private readonly ReactiveCommand<(int SessionId, string Name, string? Description), RequestResult> _changeChatSessionSettingsCommand;
    private readonly ReactiveCommand<(int SessionId, string Name, int Capacity, bool IsApprovalRequired, MediaSettings Media),
        RequestResult> _changeHybridSessionSettingsCommand;
    private readonly ReactiveCommand<(int SessionId, IReadOnlyList<PermissionOverride> Overrides), RequestResult>
        _changeSessionPermissionsCommand;

    private readonly UserActions _users;
    private readonly AutoConnectVM _autoConnect;
    private readonly ServerNoticesVM _serverNotices;
    private readonly ChatPushReporter _pushReporter;
    private readonly LastSessionKeeper _lastSession;

    // DI
    private readonly ApplicationLoader _applicationLoader;
    private readonly INotificationService _notifications;
    private readonly IBehaviorService _behaviorService;
    private readonly IAccountingService _accounting;
    private readonly IAvatarService _avatars;
    private readonly PushRegistration _pushRegistration;
    private readonly DeletedAccountCleaner _deletedAccounts;
    private readonly ChatSessionServices _chatServices;
    private readonly Func<HybridSessionServices> _hybridServices;
    private readonly Func<ConnectWindowVM> _createConnectWindow;
    private readonly Func<SettingsWindowVM> _createSettings;
    private readonly ILogger<MainWindowVM> _logger;
    // Where a shared theme is installed; absent in tests
    private readonly Client.Application.Settings.IAppearanceService? _appearance;
    // Absent in tests
    private readonly Client.Application.Attenuation.IAttenuationController? _attenuation;

    public MainWindowVM(
        IBehaviorService behaviorService,
        IAccountingService accounting,
        ICoordinatorFactory coordinatorFactory,
        ApplicationLoader applicationLoader,
        IAvatarService avatars,
        IUserNotesRepository userNotes,
        IChatReadStateRepository chatReads,
        INotificationService notifications,
        IHotKeysService hotKeys,
        PushRegistration pushRegistration,
        DeletedAccountCleaner deletedAccounts,
        IPeerPlaybackService playback,
        IVoiceActivityService voiceActivity,
        IScreenWatchService screenWatch,
        PeerStatsService peerStats,
        SessionListPreferences listPreferences,
        ChatSessionServices chatServices,
        Func<HybridSessionServices> hybridServices,
        LastSessionKeeper lastSession,
        ILoggerFactory loggerFactory,
        Func<ConnectWindowVM> createConnectWindow,
        Func<SettingsWindowVM> createSettings,
        Client.Application.Sounds.ISoundService? sounds = null,
        AutoIdleService? autoIdle = null,
        Client.Application.Tasks.ITaskTracker? taskTracker = null,
        Client.Application.Settings.IAppearanceService? appearance = null,
        UpdaterVM? updater = null,
        Client.Application.Attenuation.IAttenuationController? attenuation = null)
    {
        _attenuation = attenuation;
        _appearance = appearance;
        _autoIdle = autoIdle;
        ChatReads = new ChatReadTracker(chatReads, loggerFactory.CreateLogger<ChatReadTracker>());
        _behaviorService = behaviorService;
        _accounting = accounting;
        _applicationLoader = applicationLoader;
        _notifications = notifications;
        _sounds = sounds;
        _avatars = avatars;
        _pushRegistration = pushRegistration;
        _deletedAccounts = deletedAccounts;
        _chatServices = chatServices;
        _hybridServices = hybridServices;
        _lastSession = lastSession;
        Updater = updater;
        // The updater asks with the dialogs of the main window
        updater?.ShowMessageBox.RegisterHandler(async context => context.SetOutput(await ShowMessageBox.Handle(context.Input)));
        _createConnectWindow = createConnectWindow;
        _createSettings = createSettings;
        _logger = loggerFactory.CreateLogger<MainWindowVM>();
        Client.Avalonia.Controls.Chat.ChatOpenTrace.Sink = LogChatOpen;
        Notifications = new NotificationCenterVM(notifications);
        _taskTracker = taskTracker ?? new Client.Application.Tasks.TaskTracker();
        Tasks = new Client.ViewModels.Tasks.TasksVM(_taskTracker);
        StatusLine.StatusChanged += OnStatusChanged;
        _hotKeys = hotKeys;
        hotKeys.Triggered += OnHotKey;
        hotKeys.Released += OnHotKeyReleased;
        hotKeys.SettingsChanged += () => Dispatcher.UIThread.Post(ApplyPushToTalk);
        behaviorService.SettingsChanged += settings =>
            Dispatcher.UIThread.Post(() => ApplySessionBehavior(HybridSession, settings));

        var isConnected = this.WatchProperty(nameof(IsConnected), vm => vm.IsConnected);
        _users = new UserActions(() => _coordinatorSession, () => User, isConnected, avatars, notifications, Access,
            ShowMessageBox, ShowEditProfileWindow, ShowUserProfileWindow, ShowAccountSecurityWindow, userNotes)
        {
            SecurityHooks = CreateSecurityHooks()
        };

        OpenSettingsCommand = ReactiveCommand.CreateFromTask(async () => await ShowSettings.Handle(_createSettings()));
        CreateLaunchModeCommands();
        OpenAboutCommand = ReactiveCommand.CreateFromTask(() =>
            OpenLinkAsync(FlowRateLinks.Parse(FlowRateLinks.Settings("about"))!));
        CreateStatusNotices();
        OpenServerSettingsCommand = ReactiveCommand.CreateFromTask(OpenServerSettings);
        ConnectCommand = ReactiveCommand.CreateFromTask(ConnectToCoordinator);
        DisconnectCommand = ReactiveCommand.CreateFromTask(Disconnect);
        CreateSessionCommand = ReactiveCommand.CreateFromTask(() => CreateNewSession(null, CreateStep.Channel));
        CreatePrivateChatCommand = ReactiveCommand.CreateFromTask(() => CreateNewSession(null, CreateStep.Person));
        OpenContactsCommand = ReactiveCommand.CreateFromTask(OpenContacts);
        OpenReportsCommand = ReactiveCommand.CreateFromTask(OpenReports);
        ToggleFullscreenCommand = ReactiveCommand.Create(() => { IsContentFullScreen = !IsContentFullScreen; });
        ShowHybridSessionCommand = ReactiveCommand.Create(() => ChangeContent(OpenedSessions?.HybridSession));
        _changeChatSessionSettingsCommand = ReactiveCommand.CreateFromTask<(int SessionId, string Name, string? Description), RequestResult>(
            change => _coordinatorSession!.ChangeChatSessionSettings(change.SessionId, change.Name, change.Description));
        _changeHybridSessionSettingsCommand = ReactiveCommand
            .CreateFromTask<(int SessionId, string Name, int Capacity, bool IsApprovalRequired, MediaSettings Media),
                RequestResult>(
                change => _coordinatorSession!.ChangeHybridSessionSettings(change.SessionId, change.Name,
                    change.Capacity, change.IsApprovalRequired, change.Media));
        _changeSessionPermissionsCommand = ReactiveCommand.CreateFromTask<(int SessionId, IReadOnlyList<PermissionOverride> Overrides), RequestResult>(
                change => _coordinatorSession!.ChangeSessionPermissions(change.SessionId, change.Overrides));

        // Leaves only the session asked for: the menu may have been opened before we moved to another one
        var leaveHybridSessionCommand = ReactiveCommand.Create<int>(sessionId =>
        {
            if (HybridSession is { } session && session.Model.Id == sessionId)
                session.CloseSession();
        });

        SessionsList = new SessionsListVM(ConnectCommand,
            ReactiveCommand.CreateFromTask<SessionModel>(OpenSession),
            ReactiveCommand.Create<int>(chatId =>
            {
                if (CurrentContent is ActiveChatSessionVM chat && chat.Id == chatId)
                    ChangeContent(null);
            }),
            leaveHybridSessionCommand,
            ReactiveCommand.CreateFromTask<SessionModel>(EditSession, isConnected),
            ReactiveCommand.CreateFromTask<SessionModel>(EditSessionPermissions, isConnected),
            _users.ViewProfileCommand, _users.KickPeerCommand, _users.BanUserCommand, _users.AdmitPeerCommand,
            _users.PokePeerCommand,
            ReactiveCommand.CreateFromTask<int?>(categoryId => CreateNewSession(categoryId,
                categoryId == null && SessionsList!.IsPrivateMode ? CreateStep.Person : CreateStep.Channel)),
            playback, voiceActivity, screenWatch, peerStats, listPreferences,
            ChatReads,
            Access,
            loggerFactory.CreateLogger<SessionsListVM>())
        {
            OpenDirectChatCommand = _users.OpenDirectChatCommand,
            Relations = _users.Relations
        };
        ServerTitle = new ServerTitleVM(CreateSessionCommand, SessionsList.CreateCategoryCommand,
            OpenServerSettingsCommand, DisconnectCommand, _users.ManageSecurityCommand, OpenContactsCommand,
                OpenReportsCommand, Access)
        { SessionList = SessionsList };
        SessionsList.ShowGroupEditor = ShowCreateSessionWindow;
        SessionsList.Avatars = _avatars;
        SessionsList.Drafts = chatServices.Drafts;
        SessionsList.MovePeerCommand = _users.MovePeerCommand;
        _users.OpenDirectChat = user => OpenDirectChatAsync(user, call: false);
        _users.CallUser = user => OpenDirectChatAsync(user, call: true);
        _users.FindDirectChat = SessionsList.FindDirectChat;
        _users.ReportUser = ReportAsync;
        UserCard = new UserCardVM(_users.EditProfileCommand, _users.ViewProfileCommand, _users.SetStatusCommand);
        _autoConnect = new AutoConnectVM(coordinatorFactory, accounting, behaviorService, StatusLine, ShowMessageBox,
            session => LoginPromptVM.Attach(session, AskLogin), () => _coordinatorSession != null,
            (serverName, stage) =>
            {
                if (serverName != null)
                    StartupServerName = serverName;
                StartupStage = stage;
            }, _logger);
        _serverNotices = new ServerNoticesVM(notifications, ShowMessageBox, () => _coordinatorSession, SetStatus,
            _users.ManageSecurityCommand);

        _pushReporter = new ChatPushReporter(
            () => IsConnected && _coordinatorSession is { CoordinatorModel.Id: { } id } session ? (session, id) : null,
            chatId => SessionsList.Sessions.OfType<ChatSessionVM>().FirstOrDefault(chat => chat.Model.Id == chatId),
            loggerFactory.CreateLogger<ChatPushReporter>());
    }

    /// <summary>
    /// Raised on the UI thread with a message somebody else sent to a chat that is not muted, in
    /// the form a push carries, for a platform that notifies about it while off the screen.
    /// </summary>
    public event Action<PushPayload>? ChatMessageReceived
    {
        add => _pushReporter.Reported += value;
        remove => _pushReporter.Reported -= value;
    }

    private readonly IHotKeysService _hotKeys;

    /// <summary>
    /// A hot key acts on the hybrid session we are in, as its button does, and on nothing without one. The
    /// keys of a call act on the call ringing now.
    /// </summary>
    private void OnHotKey(HotKeyAction action)
    {
        switch (action)
        {
            case HotKeyAction.AcceptCall:
                _ = AnswerRingingCallAsync(global::Shared.Models.DataTransferObjects.ChatCallAction.Join);
                return;
            case HotKeyAction.DeclineCall:
                _ = AnswerRingingCallAsync(global::Shared.Models.DataTransferObjects.ChatCallAction.Decline);
                return;
        }

        if (HybridSession is not { } session)
            return;

        if (action == HotKeyAction.PushToTalk)
        {
            session.Voice.SetPushToTalkHeld(true);
            return;
        }

        System.Windows.Input.ICommand command = action switch
        {
            HotKeyAction.ToggleMicrophone => session.StatusBar.ToggleMicrophoneCommand,
            HotKeyAction.ToggleSound => session.StatusBar.ToggleSoundCommand,
            HotKeyAction.ToggleAfk => session.StatusBar.ToggleAfkCommand,
            HotKeyAction.ToggleScreenShare => session.StatusBar.ToggleScreenShareCommand,
            HotKeyAction.LeaveSession => session.StatusBar.CloseCommand,
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null)
        };

        if (command.CanExecute(null))
            command.Execute(null);
    }

    private void OnHotKeyReleased(HotKeyAction action)
    {
        if (action == HotKeyAction.PushToTalk)
            HybridSession?.Voice.SetPushToTalkHeld(false);
    }

    // Push to talk is on while it has keys, and follows them when they change
    private void ApplyPushToTalk() => HybridSession?.Voice.SetPushToTalkEnabled(_hotKeys.Current.IsPushToTalkEnabled);

    private static void ApplySessionBehavior(ActiveHybridSessionVM? session, BehaviorSettings settings)
    {
        if (session == null)
            return;

        session.Voice.SetMutedSpeechWarnings(settings.IsMutedMicrophoneWarningEnabled, settings.IsPushToTalkWarningEnabled);
        session.Watch.SetHiddenStreamDecodeStop(settings.HiddenStreamDecodeStop);
        session.Watch.IsAutoPictureInPictureEnabled = settings.IsAutoPictureInPictureEnabled;
    }

    private async Task LoadSessionBehaviorAsync(ActiveHybridSessionVM session)
    {
        try
        {
            ApplySessionBehavior(session, await _behaviorService.GetSettingsAsync());
        }
        catch (Exception exception)
        {
            // The warnings stay on, as they are by default
            _logger.LogWarning(exception, "Failed to read the warnings of talking while muted");
        }
    }

    public async Task Initialize(Action? onInitialized = null, Func<Task>? fadeOutStartupScreen = null)
    {
        if (onInitialized != null && !System.IO.File.Exists(DevelopmentWarningPreferencePath))
        {
            onInitialized();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            _developmentWarningAnswer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            IsDevelopmentWarningShown = true;
            await _developmentWarningAnswer.Task;
            IsDevelopmentWarningLeaving = true;
            await Task.Delay(Motion.Get(MotionDuration.Medium));
            if (DoNotShowDevelopmentWarning)
            {
                try
                {
                    System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(DevelopmentWarningPreferencePath)!);
                    await System.IO.File.WriteAllTextAsync(DevelopmentWarningPreferencePath, "dismissed");
                }
                catch (Exception exception)
                {
                    _logger.LogWarning(exception, "Could not save the development warning preference");
                }
            }
            IsDevelopmentWarningShown = false;
            IsDevelopmentWarningLeaving = false;
            _developmentWarningAnswer = null;
        }

        await StatusLine.SetAsync(() => Strings.Get("main.status.loading"), true);

        ApplicationLoadResult result;

        // A database this build cannot open is not the end: the user may start with a new one
        while (true)
        {
            result = await _applicationLoader.InitializeAsync(async dialog => await AskDatabasePassword.Handle(dialog),
                stage => StartupStage = Strings.Get(stage switch
                {
                    ApplicationLoadStage.Database => "main.startup.stage.database",
                    ApplicationLoadStage.Components => "main.startup.stage.components",
                    _ => "main.startup.stage.settings"
                }));

            if (!ApplicationLoader.CanResetDatabase(result))
                break;

            if (!await OfferDatabaseResetAsync(result))
            {
                // Leaving instead of typing the password is the user's choice, not a failure
                Environment.Exit(result == ApplicationLoadResult.DatabaseLocked ? 0 : -1);
                return;
            }

            if (!await _applicationLoader.ResetDatabaseAsync())
            {
                result = ApplicationLoadResult.DatabaseError;
                break;
            }
        }

        if (result != ApplicationLoadResult.NoError)
        {
            var error = new MessageBoxVM(Icon.Fatal, Buttons.Ok,
                GetInitializationErrorMessage(result), Strings.Get("main.startup.title"));
            if (Client.Core.Media.MediaRuntime.IsEnabled && result is
                ApplicationLoadResult.MediaComponentsBroken or ApplicationLoadResult.NativeAssembliesFailedToLoad
                or ApplicationLoadResult.NativeLibraryFail)
                error.ButtonsList.Insert(0, new ButtonVM(Strings.Get("main.startup.restartWithoutMedia"), error.NoCommand));

            if (await ShowMessageBox.Handle(error) == Result.No)
            {
                try
                {
                    await RestartWithoutMedia.Handle(default);
                    return;
                }
                catch (Exception exception)
                {
                    _logger.LogError(exception, "Could not restart without media");
                    await ShowMessageBox.Handle(new MessageBoxVM(Icon.Error, Buttons.Ok,
                        Strings.Get("main.startup.restartFailed"), Strings.Get("main.startup.title")));
                }
            }

            if (result is ApplicationLoadResult.MediaComponentsBroken or ApplicationLoadResult.NativeAssembliesFailedToLoad
                or ApplicationLoadResult.NativeLibraryFail)
                Client.Tools.AppInfo.AppRestart.ExitAfterNativeFailure();
            Environment.Exit(-1);
            return;
        }

        await StatusLine.SetAsync(() => Strings.Get("main.status.offline"), false);

        IsInitialized = true;

        // Desktop keeps the window hidden until its saved appearance and chrome are ready.
        onInitialized?.Invoke();

        // Showing the desktop window schedules Loaded; let it register the session dialogs before
        // auto connection can ask for credentials or certificate trust.
        if (onInitialized != null)
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

        // The startup screen stays while the saved server is connected to, so the interface shows up connected.
        // Message boxes and login prompts lie over the screen; the connect window needs the interface and takes
        // the screen away first, as does the user skipping the connection.
        var revealed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? hiding = null;
        _revealStartup = () =>
        {
            hiding ??= HideStartupScreenAsync(fadeOutStartupScreen);
            revealed.TrySetResult();
            return hiding;
        };

        // A link the application was opened with to connect somewhere takes the place of the saved server
        var startupLink = ListenForLinks();
        // The server whose page the browser client came from fills the connect form, while none is saved yet
        if (startupLink == null && IncomingLinks.TakeSiteServer() is { } siteServer
            && !(await _accounting.GetAllSavedCoordinatorsAsync()).Any())
            startupLink = siteServer;

        Task connecting = Task.CompletedTask;
        var skipped = CancellationToken.None;
        if (!ReplacesStartupConnection(startupLink) && await GetStartupConnectionAsync() is var (coordinator, user))
        {
            _startupConnection = new CancellationTokenSource();
            skipped = _startupConnection.Token;
            IsStartupConnecting = true;
            connecting = AutoConnectToCoordinator(coordinator, user, skipped);
            await Task.WhenAny(connecting, revealed.Task, Task.Delay(Timeout.Infinite, skipped)
                .ContinueWith(_ => { }, TaskScheduler.Default));
            IsStartupConnecting = false;
            _startupConnection = null;
            if (skipped.IsCancellationRequested && _coordinatorSession == null)
                await SetStatus("main.status.offline", false);
        }

        // The desktop transition holds a snapshot of the main interface: it is taken once the connection, if any,
        // has filled it, so revealing the live interface cannot jump
        await _revealStartup();
        _revealStartup = null;

        // Not awaited: a slow network must not hold anything back
        if (CanUpdate && Updater is { } updater)
            _ = updater.CheckOnStartupAsync();

        // Not awaited either: the start is not over until the user is done with the form the link opens. A link to
        // approve a device waits for the saved server, which it needs
        if (startupLink != null)
            _ = OpenLinkAfterStartupAsync(startupLink, connecting, skipped);
        else
            _startupOver.TrySetResult();
        ListenForShares();

        // The start is over once the connection is, as before: what the host does next (a call from a notification)
        // must not connect alongside it. A skipped one ends by itself and connects nothing
        if (!skipped.IsCancellationRequested)
            await connecting;
    }

    /// <summary>The saved server and account to connect to at start, with their secrets; null for none.</summary>
    private async Task<(SavedCoordinatorModel Coordinator, SavedUserModel User)?> GetStartupConnectionAsync()
    {
        if (Client.Tools.AppInfo.LaunchOptions.Current.PreventAutoConnect
            || !(await _behaviorService.GetSettingsAsync()).IsAutoConnectEnabled
            || await _behaviorService.GetAutoConnectInstance() is not { } autoConnect)
            return null;

        // The account is read again with its secrets: the server password is kept in the vault, not in the
        // database the auto connection instance comes from
        var saved = (await _accounting.GetAllSavedCoordinatorsAsync())
            .FirstOrDefault(server => server.CoordinatorId == autoConnect.Coordinator.CoordinatorId);
        var user = saved?.Users.FirstOrDefault(account => account.Id == autoConnect.User.Id);
        return (saved ?? autoConnect.Coordinator, user ?? autoConnect.User);
    }

    // Takes the startup screen away while the start connects: set only until the start is over
    private Func<Task>? _revealStartup;

    // Cancelled by the skip button of the startup screen
    private CancellationTokenSource? _startupConnection;

    /// <summary>The startup screen waits for the saved server, and offers to skip it.</summary>
    public bool IsStartupConnecting
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>Stops waiting for the saved server at start: the interface opens offline.</summary>
    public void SkipStartupConnection() => _startupConnection?.Cancel();

    /// <summary>
    /// Takes the startup screen away before something only the interface can show; nothing once the start is over.
    /// </summary>
    private Task RevealStartupAsync() => _revealStartup?.Invoke() ?? Task.CompletedTask;

    // The content under the screen has been laid out all along, so the screen leaves at once; it is out
    // of the window after its fade, so its ring stops turning
    private static string DevelopmentWarningPreferencePath => System.IO.Path.Combine(
        AppDirectories.Data, "development-warning-dismissed");

    private async Task HideStartupScreenAsync(Func<Task>? fadeOutStartupScreen)
    {
        IsStartupScreenLeaving = true;
        if (fadeOutStartupScreen != null)
            await fadeOutStartupScreen();
        else
            await Task.Delay(Motion.Get(MotionDuration.Startup));
        IsStartupScreenShown = false;
    }

    /// <returns>Whether the user chose to start with a new database.</returns>
    private async Task<bool> OfferDatabaseResetAsync(ApplicationLoadResult result)
    {
        // A forgotten password is no error, the user only gave up on it
        var text = result == ApplicationLoadResult.DatabaseLocked
            ? Strings.Get("main.startup.resetForgottenPassword")
            : Strings.Format("main.startup.resetOffer", ("reason", Strings.Get(GetInitializationErrorReason(result))));

        var answer = await ShowMessageBox.Handle(new MessageBoxVM(
            result == ApplicationLoadResult.DatabaseLocked ? Icon.KeyQuestion : Icon.Fatal, Buttons.YesNo,
            text, Strings.Get(result == ApplicationLoadResult.DatabaseLocked ? "main.startup.resetTitle" : "main.startup.title")));

        return answer == Result.Yes;
    }

    private static string GetInitializationErrorMessage(ApplicationLoadResult result) =>
        Strings.Format("main.startup.failed", ("reason", Strings.Get(GetInitializationErrorReason(result))));

    /// <returns>The key of the text that names the reason.</returns>
    private static string GetInitializationErrorReason(ApplicationLoadResult result) => result switch
    {
        ApplicationLoadResult.UnexpectedError => "main.startup.unexpectedError",
        ApplicationLoadResult.DatabaseError => "main.startup.databaseError",
        ApplicationLoadResult.DatabaseCorrupted => "main.startup.databaseCorrupted",
        ApplicationLoadResult.DatabaseNewerThanApplication => "main.startup.databaseNewer",
        ApplicationLoadResult.DatabaseInUse => "main.startup.databaseInUse",
        ApplicationLoadResult.NativeAssembliesFailedToLoad => "main.startup.nativeLibraries",
        ApplicationLoadResult.MediaComponentsBroken => "main.startup.mediaComponents",
        ApplicationLoadResult.NativeLibraryFail => "main.startup.nativeLibrary",
        _ => "main.startup.internalError"
    };

    private ActiveHybridSessionVM CreateHybridSession(HybridSessionModel sessionModel)
    {
        var session = new ActiveHybridSessionVM(sessionModel, _coordinatorSession!, _hybridServices(), ToggleFullscreenCommand,
            _users.KickPeerCommand, _users.AdmitPeerCommand);
        session.Voice.SetPushToTalkEnabled(_hotKeys.Current.IsPushToTalkEnabled);
        _ = LoadSessionBehaviorAsync(session);
        return session;
    }

    private void OnSessionClosed(IMainWindowContentVM session)
    {
        // A session that is left takes nothing into picture in picture: it is told before it is disposed
        if (session is ActiveHybridSessionVM hybrid)
            hybrid.Watch.IsAutoPictureInPictureEnabled = false;

        if (CurrentContent == session)
            ChangeContent(null);
    }

    /// <summary>
    /// Someone moved us into another session: the server keeps a place for us there, so it is joined at once,
    /// and shown when the one we left was.
    /// </summary>
    private void OnHybridSessionMovedOut(ActiveHybridSessionVM session, PeerMovedOutEvent moved)
    {
        var target = SessionsList.Sessions.FirstOrDefault(item =>
            item is HybridSessionVM && item.Model.Id == moved.TargetSessionId);
        if (target != null && OpenedSessions is { } sessions)
        {
            var wasShown = CurrentContent == session;
            var joined = sessions.Open(target.Model);
            if (wasShown && joined != null)
                ChangeContent(joined);
        }

        _ = ShowMovedAsync(moved, target?.Model.Name ?? moved.TargetSessionId.ToString());
    }

    private async Task ShowMovedAsync(PeerMovedOutEvent moved, string target)
    {
        var initiator = moved.InitiatorUserId is { } initiatorId && _coordinatorSession is { } coordinator
            ? (await coordinator.GetUser(initiatorId))?.Username ?? initiatorId.ToString()
            : "";
        _notifications.Show(NotificationType.Info, Strings.Get("hybrid.moved.title"),
            Strings.Format("hybrid.moved.text", ("session", target), ("user", initiator)));
    }

    private void OnHybridSessionChanged(ActiveHybridSessionVM? session)
    {
        HybridSession = session;
        TrackDetachedStreams(session);
        SessionsList.SetEnteredHybridSession(session?.Model.Id, session?.StatusBar);
        _ = AttachCallSessionAsync(session);
        RememberLastSession();
    }

    /// <param name="categoryId">The category the new session goes into, or null for none.</param>
    /// <param name="start">What the window opens with: a channel, or people to write to.</param>
    private async Task CreateNewSession(int? categoryId, CreateStep start)
    {
        if (_coordinatorSession == null)
            return;

        using var vm = new CreateSessionWindowVM(_coordinatorSession, new CreateSessionOptions
        {
            Start = start,
            Categories = SessionsList.MoveTargets.Select(target => new CategoryChoice(target.CategoryId, target.Name)).ToList(),
            CategoryId = categoryId
        }, _avatars);
        await ShowCreateSessionWindow.Handle(vm);
        if (vm.CreatedSession is not { } created)
            return;

        SessionsList.IsPrivateMode = true;
        await OpenSession(created);
    }

    private async Task OpenContacts()
    {
        if (_coordinatorSession == null || _contacts != null)
            return;

        using var vm = new ContactsVM(_coordinatorSession, _users.Relations,
            userId => _users.ViewProfileCommand.Execute(userId).Subscribe());
        _contacts = vm;
        try
        {
            await ShowContactsWindow.Handle(vm);
        }
        finally
        {
            _contacts = null;
        }

        if (vm.ChatWith is { } user)
            await OpenDirectChatAsync(user, call: false);
    }

    private async Task OpenServerSettings()
    {
        if (_coordinatorSession == null)
            return;

        using var vm = new ServerSettingsVM(_coordinatorSession, ServerTitle, _users.ViewProfileCommand);
        await ShowServerSettings.Handle(vm);
    }

    private async Task EditSession(SessionModel session)
    {
        if (session is ChatSessionModel { IsPrivate: false } chat)
        {
            using var chatSettings = new ChatSessionSettingsWindowVM(chat, _changeChatSessionSettingsCommand);
            await ShowChatSessionSettingsWindow.Handle(chatSettings);
            return;
        }
        if (session is not HybridSessionModel hybridSession)
            return;

        using var vm = new HybridSessionSettingsWindowVM(hybridSession, _changeHybridSessionSettingsCommand);
        await ShowHybridSessionSettingsWindow.Handle(vm);
    }

    private async Task EditSessionPermissions(SessionModel session)
    {
        if (_coordinatorSession == null)
            return;

        using var vm = new SessionPermissionsWindowVM(session, _coordinatorSession.Permissions,
            _changeSessionPermissionsCommand);
        await ShowSessionPermissionsWindow.Handle(vm);
    }

    /// <summary>Opens the direct chat with a user, made when there is none yet, and starts its call when asked.</summary>
    private async Task OpenDirectChatAsync(UserModel user, bool call)
    {
        if (_coordinatorSession is not { } coordinator) return;
        // Asked for from a profile that was opened over the contacts or the reports
        if (_contacts is { } contacts)
            await contacts.CloseCommand.Execute();
        if (_reports is { } reports)
            await reports.CloseCommand.Execute();
        var result = await coordinator.CreateConversation(new NewSessionModel("Direct",
            coordinator.GetCurrentUser().Id,
            new NewChatSessionOptions(Kind: Shared.Enums.ChatKind.Direct, MemberIds: [user.Id])));
        if (!result.IsSuccess) return;
        SessionsList.IsPrivateMode = true;
        await OpenSession(result.Value);
        if (call) await SessionsList.CallChatAsync(result.Value.Id);
    }

    private async Task OpenSession(SessionModel sessionModel)
    {
        if (sessionModel is HybridSessionModel && !Client.Core.Media.MediaRuntime.IsVoiceEnabled)
        {
            await ShowMessageBox.Handle(new MessageBoxVM(Icon.Warning, Buttons.Ok,
                Strings.Get("media.disabled.voiceSession"), Strings.Get("media.disabled.title")));
            return;
        }

        var session = OpenedSessions?.Open(sessionModel);
        if (session != null)
            ChangeContent(session);
    }

    /// <summary>
    /// The coordinator we are connected to, or null.
    /// </summary>
    public string? ConnectedCoordinatorId => IsConnected ? _coordinatorSession?.CoordinatorModel?.Id : null;

    /// <summary>
    /// Shows a chat of the connected coordinator, for a notification the user tapped.
    /// </summary>
    /// <returns>False when another coordinator is connected, none is, or the chat is not in its list.</returns>
    public bool TryShowChat(string coordinatorInstanceId, int chatId)
    {
        if (ConnectedCoordinatorId != coordinatorInstanceId)
            return false;

        var chat = SessionsList.Sessions.FirstOrDefault(session => session is ChatSessionVM && session.Model.Id == chatId);
        if (chat == null)
            return false;

        _ = OpenSession(chat.Model);
        return true;
    }

    /// <summary>
    /// Only switches what is shown: the content belongs to <see cref="OpenedSessions"/>,
    /// so hiding it never ends a session.
    /// </summary>
    private void ChangeContent(IMainWindowContentVM? content)
    {
        // Fullscreen belongs to the shown session, the window would stay without its menu
        if (content == null)
            ExitFullScreen();

        CurrentContent = content;

        switch (content)
        {
            case ActiveChatSessionVM chat:
                Client.Avalonia.Controls.Chat.ChatOpenTrace.Begin($"#{chat.Id}, {chat.Messages.Count} rows loaded");
                SessionsList.SetShownSession(chat.Id, false);
                // Let the new content complete layout and rendering before starting history work.
                Dispatcher.UIThread.Post(() =>
                {
                    if (CurrentContent == chat)
                        _ = chat.EnsureLoadedAsync();
                }, DispatcherPriority.Background);
                break;
            case ActiveHybridSessionVM hybrid:
                SessionsList.SetShownSession(hybrid.Model.Id, true);
                break;
            default:
                SessionsList.SetShownSession(null, false);
                break;
        }

        RememberLastSession();
    }

    /// <summary>Returns to the home screen while keeping chats and voice sessions available.</summary>
    public void ShowHome() => ChangeContent(null);

    public void ExitFullScreen() => IsContentFullScreen = false;
}
