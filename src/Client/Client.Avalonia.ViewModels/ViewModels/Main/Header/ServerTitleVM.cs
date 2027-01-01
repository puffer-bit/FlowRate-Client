using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Avalonia.Localization;
using ReactiveUI;
using Client.Core.Coordinator;
using Client.Application.Coordinator;
using Client.Application.Links;
using Client.ViewModels.Connections;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Main;

/// <summary>
/// The server we are connected to, shown at the top of the side panel, with its own menu.
/// </summary>
public sealed class ServerTitleVM : ReactiveObject
{
    private ICoordinatorSession? _coordinatorSession;
    
    public string? Name
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(DisplayName));
        }
    }

    /// <summary>
    /// The name of the server, or the words that there is none while offline.
    /// </summary>
    public string DisplayName => Name ?? Strings.Get("main.status.notConnected");
    
    /// <summary>
    /// Where the server is, shown under its name.
    /// </summary>
    public string? Address
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(DisplayAddress));
        }
    }

    public string DisplayAddress => Address ?? Strings.Get("main.status.offline");

    /// <summary>
    /// The link that opens the connect form on this server, with the certificate trusted here by hand when the system
    /// cannot verify it; null while offline. It carries no password or account.
    /// </summary>
    public string? ServerLink
    {
        get;
        private set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(HasServerLink));
            if (value == null)
                IsServerLinkShown = false;
        }
    }

    public bool HasServerLink => ServerLink != null;

    /// <summary>The menu shows the QR code of <see cref="ServerLink"/>.</summary>
    public bool IsServerLinkShown
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public ReactiveCommand<RxVoid, RxVoid> ToggleServerLinkCommand { get; }

    public int MaxUsersOnline
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(OnlineText));
        }
    }
    
    public int UsersOnline
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(OnlineText));
        }
    }

    /// <summary>
    /// How many users are connected, out of how many the server lets in at once.
    /// </summary>
    public string OnlineText => MaxUsersOnline == 0 ? $"{UsersOnline} / ∞" : $"{UsersOnline} / {MaxUsersOnline}";

    public string? Platform
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public string? Version
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool IsReady
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>What the current user may do; the menu offers only that.</summary>
    public AccessVM Access { get; }
    public Client.ViewModels.Sessions.List.SessionsListVM? SessionList { get; set; }
    public ReactiveCommand<RxVoid, RxVoid> ToggleListModeCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> CreateSessionCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> CreateCategoryCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> OpenSettingsCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> DisconnectCommand { get; }

    /// <summary>What the current user logs in with on this server: the password, one-time codes and passkeys.</summary>
    public ReactiveCommand<RxVoid, RxVoid> ManageSecurityCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> OpenContactsCommand { get; }

    /// <summary>The server keeps contacts; older ones do not.</summary>
    public bool HasContacts => _coordinatorSession?.HasUserRelations == true;

    public ReactiveCommand<RxVoid, RxVoid> OpenReportsCommand { get; }

    /// <summary>The server takes reports, and the current user manages them.</summary>
    public bool HasReports => _coordinatorSession?.CanManageReports == true;

    /// <summary>The reports nobody has closed yet.</summary>
    public int OpenReportCount => _coordinatorSession?.Reports.Count(report => report.IsOpen) ?? 0;

    // Raised on the socket thread
    private void OnReportsChanged() => Dispatcher.UIThread.Post(RaiseReports);

    private void RaiseReports()
    {
        this.RaisePropertyChanged(nameof(HasReports));
        this.RaisePropertyChanged(nameof(OpenReportCount));
    }

    // Raised on the socket thread, on every login too
    private void OnUserRelationsChanged() =>
        global::Avalonia.Threading.Dispatcher.UIThread.Post(() => this.RaisePropertyChanged(nameof(HasContacts)));

    public ServerTitleVM(ReactiveCommand<RxVoid, RxVoid> createSessionCommand,
        ReactiveCommand<RxVoid, RxVoid> createCategoryCommand,
        ReactiveCommand<RxVoid, RxVoid> openSettingsCommand,
        ReactiveCommand<RxVoid, RxVoid> disconnectCommand,
        ReactiveCommand<RxVoid, RxVoid> manageSecurityCommand,
        ReactiveCommand<RxVoid, RxVoid> openContactsCommand,
        ReactiveCommand<RxVoid, RxVoid> openReportsCommand, AccessVM access)
    {
        ToggleListModeCommand = ReactiveCommand.Create(() => SessionList?.ToggleListMode());
        ToggleServerLinkCommand = ReactiveCommand.Create(() => { IsServerLinkShown = HasServerLink && !IsServerLinkShown; });
        ManageSecurityCommand = manageSecurityCommand;
        OpenContactsCommand = openContactsCommand;
        OpenReportsCommand = openReportsCommand;
        Access = access;
        OpenSettingsCommand = openSettingsCommand;
        CreateSessionCommand = createSessionCommand;
        CreateCategoryCommand = createCategoryCommand;
        DisconnectCommand = disconnectCommand;

        // The title lives as long as the main window, so the subscription is never dropped
        Strings.LanguageChanged += () =>
        {
            this.RaisePropertyChanged(nameof(DisplayName));
            this.RaisePropertyChanged(nameof(DisplayAddress));
        };
    }

    public async Task AttachCoordinator(ICoordinatorSession coordinatorSession)
    {
        if (_coordinatorSession != null)
        {
            _coordinatorSession.CoordinatorReconfigured -= OnCoordinatorReconfigured;
            _coordinatorSession.OnlineUsersChanged -= OnOnlineUsersChanged;
            _coordinatorSession.UserRelationsChanged -= OnUserRelationsChanged;
            _coordinatorSession.ReportsChanged -= OnReportsChanged;
        }
        _coordinatorSession = coordinatorSession;
        _coordinatorSession.UserRelationsChanged += OnUserRelationsChanged;
        _coordinatorSession.ReportsChanged += OnReportsChanged;
        this.RaisePropertyChanged(nameof(HasContacts));
        RaiseReports();
        _coordinatorSession.CoordinatorReconfigured += OnCoordinatorReconfigured;
        _coordinatorSession.OnlineUsersChanged += OnOnlineUsersChanged;
        
        if (_coordinatorSession.ConnectionStatus == CoordinatorState.Connected)
            IsReady = true;
        
        MaxUsersOnline = _coordinatorSession.CoordinatorModel?.MaxOnlineUsers ?? 0;
        UsersOnline = _coordinatorSession.CoordinatorModel?.ConnectedUsersCount ?? 0;
        Platform = _coordinatorSession.CoordinatorModel?.ServerPlatform;
        Version = _coordinatorSession.CoordinatorModel?.ServerVersion;
        Name = _coordinatorSession.GetCoordinatorName();
        Address = _coordinatorSession.ConnectedAddress;
        ServerLink = _coordinatorSession.ConnectedHost is { } host
            ? FlowRateLinks.Connect(host,
                _coordinatorSession.ConnectedPort == ConnectWindowVM.DefaultPort ? null : _coordinatorSession.ConnectedPort,
                _coordinatorSession.TrustedFingerprint)
            : null;
    }
    
    public void DetachCoordinator()
    {
        IsReady = false;
        if (_coordinatorSession != null)
        {
            _coordinatorSession.CoordinatorReconfigured -= OnCoordinatorReconfigured;
            _coordinatorSession.OnlineUsersChanged -= OnOnlineUsersChanged;
            _coordinatorSession.ReportsChanged -= OnReportsChanged;
        }
        _coordinatorSession = null;
        RaiseReports();
        
        MaxUsersOnline = 0;
        UsersOnline = 0;
        Platform = null;
        Version = null;
        Name = null;
        Address = null;
        ServerLink = null;
    }

    // A new name or limit, saved from the control panel or by a user, shows at once
    private void OnCoordinatorReconfigured(CoordinatorSessionModel coordinator) => Dispatcher.UIThread.Post(() =>
    {
        if (_coordinatorSession == null)
            return;

        MaxUsersOnline = coordinator.MaxOnlineUsers;
        UsersOnline = coordinator.ConnectedUsersCount;
        Name = _coordinatorSession.GetCoordinatorName();
    });

    private void OnOnlineUsersChanged(int connectedUsersCount) => Dispatcher.UIThread.Post(() =>
    {
        if (_coordinatorSession != null)
            UsersOnline = connectedUsersCount;
    });

    public void Update()
    {
        
    }
}