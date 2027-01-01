using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Client.Application.Coordinator.Users;
using Client.Application.Sessions.Hybrid;
using Client.Avalonia.Styles.Animation;
using Client.Core.Coordinator;
using Client.Core.Sessions;
using Client.Core.Sessions.Hybrid;
using Client.Core.Users;
using Client.ViewModels.Dialogs;
using Client.ViewModels.Sessions.Hybrid;
using Client.ViewModels.People;
using ReactiveUI;
using Shared.Models.Media;
using Shared.Enums;

using Result = Client.ViewModels.Dialogs.Result;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.List;

public sealed class HybridSessionVM : ReactiveObject, ISessionVM
{
    // Session data
    public SessionModel Model
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            UpdateCapacityStatus();
        }
    }

    // UI
    public bool IsEntered
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);

            foreach (var peer in Peers)
                peer.IsInEnteredSession = value;
        }
    }

    private HybridSessionStatusBarVM? _sessionControls;

    public void SetSessionControls(HybridSessionStatusBarVM? controls)
    {
        _sessionControls = controls;
        foreach (var peer in Peers)
            peer.SetSessionControls(controls);
    }

    private IReadOnlySet<int>? _drawingBans;
    private Action<int, bool>? _forbidDrawing;

    /// <summary>Offers in the menus of the peers to forbid them to draw on our screen, or to allow it again.</summary>
    /// <param name="forbidden">Who may not draw now; null while there is nothing to draw on.</param>
    public void SetDrawingBans(IReadOnlySet<int>? forbidden, Action<int, bool>? forbid)
    {
        _drawingBans = forbidden;
        _forbidDrawing = forbid;
        foreach (var peer in Peers)
            ApplyDrawingBans(peer);
    }

    private void ApplyDrawingBans(PeerVM peer)
    {
        peer.CanForbidDrawing = _drawingBans != null;
        peer.IsDrawingForbidden = _drawingBans?.Contains(peer.PeerData.UserId) == true;
    }

    /// <summary>The application runs without voice, as with --no-media: the session cannot be entered.</summary>
    public bool IsVoiceUnavailable => !Client.Core.Media.MediaRuntime.IsVoiceEnabled;

    public bool IsShown
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool IsLeaving
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public CategoryZone Zone
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    } = CategoryZone.None;

    public bool IsFolded
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool IsDragged
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public IReadOnlyList<MoveTargetVM> MoveTargets { get; set; } = [];

    /// <summary>A peer of another session is dragged over this one and would be moved here.</summary>
    public bool IsDropTarget
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The current user may change and delete the session, by role.</summary>
    public bool CanManage
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The roles of the current user let it move the session to another category.</summary>
    public bool CanArrange
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    // What the current user may do, as of the last ApplyAccess
    private CoordinatorPermissions _permissions = CoordinatorPermissions.None;

    public bool IsCorrupted
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(HasStatusWarning));
            this.RaisePropertyChanged(nameof(ShowsFullWarning));
        }
    }

    public bool IsFull => Model is HybridSessionModel { Capacity: > 0 and var capacity }
                          && Peers.Count(peer => !peer.IsLeaving) >= capacity;
    public bool HasStatusWarning => IsCorrupted || IsFull;
    public bool ShowsFullWarning => IsFull && !IsCorrupted;

    public ObservableCollection<PeerVM> Peers { get; } = new();

    private void UpdateCapacityStatus()
    {
        this.RaisePropertyChanged(nameof(IsFull));
        this.RaisePropertyChanged(nameof(HasStatusWarning));
        this.RaisePropertyChanged(nameof(ShowsFullWarning));
    }

    public PeerVM? SelectedPeer
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    private readonly int _currentUserId;
    private readonly IPeerPlaybackService _playbackService;
    private readonly IScreenWatchService _screenWatch;
    private readonly PeerStatsService _peerStats;
    private readonly ReactiveCommand<int, RxVoid> _viewProfileCommand;

    /// <summary>Given to the peers for their menus: the direct chat with them.</summary>
    public ReactiveCommand<int, RxVoid>? OpenDirectChatCommand { get; init; }

    /// <summary>Given to the peers for their menus: contacts and blocking.</summary>
    public RelationActions? Relations { get; init; }

    public void RefreshRelations()
    {
        foreach (var peer in Peers)
            peer.RefreshRelation();
    }

    private readonly ReactiveCommand<(int SessionId, int UserId), RxVoid> _kickPeerCommand;
    private readonly ReactiveCommand<(int UserId, string Name), RxVoid> _banUserCommand;
    private readonly ReactiveCommand<(int SessionId, int UserId, bool IsApproved), RxVoid> _admitPeerCommand;
    private readonly ReactiveCommand<(int SessionId, int UserId, string? Message), RxVoid> _pokePeerCommand;

    public Interaction<MessageBoxVM, Result> ShowMessageBox { get; }

    // Reactive commands
    public ReactiveCommand<int, RxVoid> DeleteSessionCommand { get; set; }
    public ReactiveCommand<SessionModel, RxVoid> ShowSessionCommand { get; set; }
    public ReactiveCommand<int, RxVoid> LeaveSessionCommand { get; set; }
    public ReactiveCommand<SessionModel, RxVoid> EditSessionCommand { get; }
    public ReactiveCommand<SessionModel, RxVoid> EditPermissionsCommand { get; }

    public HybridSessionVM(
        HybridSessionModel model,
        int currentUserId,
        IPeerPlaybackService playbackService,
        IScreenWatchService screenWatch,
        PeerStatsService peerStats,
        ReactiveCommand<SessionModel, RxVoid> showSessionCommand,
        ReactiveCommand<int, RxVoid> leaveSessionCommand,
        ReactiveCommand<SessionModel, RxVoid> editSessionCommand,
        ReactiveCommand<SessionModel, RxVoid> editPermissionsCommand,
        ReactiveCommand<int, RxVoid> deleteSessionCommand,
        ReactiveCommand<int, RxVoid> viewProfileCommand,
        ReactiveCommand<(int SessionId, int UserId), RxVoid> kickPeerCommand,
        ReactiveCommand<(int UserId, string Name), RxVoid> banUserCommand,
        ReactiveCommand<(int SessionId, int UserId, bool IsApproved), RxVoid> admitPeerCommand,
        ReactiveCommand<(int SessionId, int UserId, string? Message), RxVoid> pokePeerCommand)
    {
        Model = model;
        Peers.CollectionChanged += (_, _) => UpdateCapacityStatus();

        _currentUserId = currentUserId;
        _playbackService = playbackService;
        _screenWatch = screenWatch;
        _peerStats = peerStats;
        _viewProfileCommand = viewProfileCommand;
        _kickPeerCommand = kickPeerCommand;
        _banUserCommand = banUserCommand;
        _admitPeerCommand = admitPeerCommand;
        _pokePeerCommand = pokePeerCommand;

        ShowMessageBox = new Interaction<MessageBoxVM, Result>();

        ShowSessionCommand = showSessionCommand;
        LeaveSessionCommand = leaveSessionCommand;
        EditSessionCommand = editSessionCommand;
        EditPermissionsCommand = editPermissionsCommand;
        DeleteSessionCommand = deleteSessionCommand;
    }

    /// <summary>
    /// Joins this session, or brings it back on screen when we are already in it.
    /// </summary>
    public void Connect()
    {
        if (!CanJoin && !IsEntered)
            return;

        ShowSessionCommand.Execute(Model).Subscribe();
    }

    /// <summary>
    /// Adds the peer without its user data, which the list requests for all peers at once and
    /// attaches with <see cref="UpdateUserModel"/>.
    /// </summary>
    public void AddPeerToSession(PeerModel peerModel)
    {
        var peer = Peers.FirstOrDefault(p => p.PeerData.UserId == peerModel.UserId);
        if (peer is { IsLeaving: false })
        {
            peer.UpdatePeerModel(peerModel);
            ApplyAccess(peer);
            return;
        }

        // Came back while the old row was still folding away; the new one replaces it at once
        if (peer != null)
            Peers.Remove(peer);

        var added = new PeerVM(peerModel, peerModel.UserId == _currentUserId, _playbackService,
            _viewProfileCommand, ToggleScreenWatch, KickPeer, BanPeer, AdmitPeer, PokePeer)
        {
            OpenDirectChatCommand = OpenDirectChatCommand,
            Relations = Relations,
            IsInEnteredSession = IsEntered,
            IsWatchingScreen = _screenWatch.IsWatching(Model.Id, peerModel.UserId),
            CameraWatchAction = (peer, isWatching) => _screenWatch.RequestCamera(Model.Id, peer.PeerData.UserId, isWatching),
            GetConnectionStats = () => _peerStats.Get(Model.Id, peerModel.UserId),
            ForbidDrawingAction = (peer, isForbidden) => _forbidDrawing?.Invoke(peer.PeerData.UserId, isForbidden)
        };
        added.IsWatchingCamera = _screenWatch.GetCamera(Model.Id, peerModel.UserId).IsWatched;
        UpdateWatchBlocks(added);
        added.SetSessionControls(_sessionControls);
        ApplyDrawingBans(added);
        ApplyAccess(added);
        Peers.Insert(SortedIndexOf(added), added);
    }

    /// <summary>Where the peer belongs among the others, which stand in the order of their names.</summary>
    private int SortedIndexOf(PeerVM peer)
    {
        var index = 0;
        foreach (var other in Peers)
        {
            if (other != peer && ComparePeers(other, peer) <= 0)
                index++;
        }

        return index;
    }

    private static int ComparePeers(PeerVM a, PeerVM b)
    {
        var byName = string.Compare(a.DisplayedName, b.DisplayedName, System.StringComparison.CurrentCultureIgnoreCase);
        return byName != 0 ? byName : a.PeerData.UserId.CompareTo(b.PeerData.UserId);
    }

    /// <summary>
    /// Shows what the current user may do in the session and to its peers, after their roles and whether they
    /// host it. Called again whenever the roles or the session change.
    /// </summary>
    /// <summary>The roles of the current user let it see the session. The server sends no session it may not see.</summary>
    public bool CanView
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = true;

    /// <summary>The roles of the current user let it join the session.</summary>
    public bool CanJoin
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = true;

    /// <summary>The roles of the current user let it change what roles may do in the session.</summary>
    public bool CanEditPermissions
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public void ApplyAccess(CoordinatorPermissions permissions)
    {
        _permissions = permissions;
        CanManage = permissions.CanInSession(Permission.ManageSessions);
        CanArrange = permissions.Has(Permission.ManageSessions);
        CanView = permissions.HasIn(Model, Permission.ViewSessions);
        CanJoin = permissions.HasIn(Model, Permission.JoinSessions);
        CanEditPermissions = permissions.Has(Permission.ManageSessions | Permission.ManageRoles);

        foreach (var peer in Peers)
            ApplyAccess(peer);
    }

    /// <summary>Takes a member out of the group whose call this is: chat ID, user ID and name.</summary>
    public Func<int, int, string, Task>? RemoveFromGroup { get; set; }

    /// <summary>
    /// We are in this chat call. Out of it its peers are only shown: kicks and pokes are for those in the call.
    /// </summary>
    public bool IsInCall
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            foreach (var peer in Peers) ApplyAccess(peer);
        }
    }

    private void ApplyAccess(PeerVM peer)
    {
        // A chat call goes by the group, not by server roles: everyone speaks and shares, its owner kicks
        if (Model is HybridSessionModel { CallId: not null } call)
        {
            var isOwner = call.CallOwnerUserId == _currentUserId;
            peer.IsOwner = call.CallOwnerUserId == peer.PeerData.UserId;
            peer.IsVoiceForbidden = false;
            peer.CanKick = IsInCall && !peer.IsCurrentUser && isOwner;
            peer.CanRemoveFromGroup = !peer.IsCurrentUser && isOwner && RemoveFromGroup != null;
            peer.RemoveFromGroupAction = p => _ = RemoveFromGroup?.Invoke(Model.Id, p.PeerData.UserId, p.DisplayedName);
            peer.CanMove = false;
            peer.CanApprove = false;
            peer.IsPokeAllowed = IsInCall && !peer.IsCurrentUser;
            peer.CanBan = !peer.IsCurrentUser && _permissions.Has(Permission.BanMembers)
                          && _permissions.Outranks(peer.UserData?.RoleIds ?? []);
            return;
        }
        peer.IsVoiceForbidden = (peer.IsCurrentUser || peer.UserData != null)
            && !_permissions.InSession(Model, peer.IsCurrentUser ? _permissions.RoleIds : peer.UserData!.RoleIds)
                .HasFlag(Permission.Speak);
        peer.CanKick = !peer.IsCurrentUser
                       && _permissions.CanInSessionOn(Permission.KickMembers, peer.UserData?.RoleIds ?? []);
        // As the server checks it: a role moves only users below it
        peer.CanMove = !peer.IsCurrentUser && _permissions.HasIn(Model, Permission.MoveMembers)
                       && _permissions.Outranks(peer.UserData?.RoleIds ?? []);
        peer.CanApprove = !peer.IsCurrentUser && peer.IsWaiting
                          && _permissions.CanInSession(Permission.ApproveMembers);
        peer.IsPokeAllowed = !peer.IsCurrentUser && _permissions.HasIn(Model, Permission.PokeMembers);
        // A ban is of the coordinator, not of the session, so hosting it gives no right to it
        peer.CanBan = !peer.IsCurrentUser && _permissions.Has(Permission.BanMembers)
                      && _permissions.Outranks(peer.UserData?.RoleIds ?? []);
    }

    private void AdmitPeer(PeerVM peer, bool isApproved)
    {
        if (!peer.IsCurrentUser)
            _admitPeerCommand.Execute((Model.Id, peer.PeerData.UserId, isApproved)).Subscribe();
    }

    private void KickPeer(PeerVM peer)
    {
        if (!peer.IsCurrentUser)
            _kickPeerCommand.Execute((Model.Id, peer.PeerData.UserId)).Subscribe();
    }

    private void PokePeer(PeerVM peer, string? message)
    {
        if (!peer.IsCurrentUser)
            _pokePeerCommand.Execute((Model.Id, peer.PeerData.UserId, message)).Subscribe();
    }

    private void BanPeer(PeerVM peer)
    {
        if (!peer.IsCurrentUser)
            _banUserCommand.Execute((peer.PeerData.UserId, peer.DisplayedName)).Subscribe();
    }

    /// <summary>
    /// Asks the session we are in to watch the screen of the peer or to stop, and shows the session
    /// when the screen is about to appear there.
    /// </summary>
    private void ToggleScreenWatch(PeerVM peer)
    {
        var isWatching = !peer.IsWatchingScreen;

        // The list tells why
        if (isWatching && peer.ScreenBlockText != null)
            return;

        _screenWatch.Request(Model.Id, peer.PeerData.UserId, isWatching);

        if (isWatching)
            Connect();
    }

    public async Task RemovePeerFromSession(int userId)
    {
        var peer = Peers.FirstOrDefault(p => p.PeerData.UserId == userId && !p.IsLeaving);
        if (peer == null)
            return;

        if (SelectedPeer == peer)
            SelectedPeer = null;

        // The row folds away first, so the rows below slide up instead of jumping
        peer.IsLeaving = true;
        UpdateCapacityStatus();
        await Task.Delay(Presence.LeaveTime);

        Peers.Remove(peer);
    }

    /// <summary>
    /// Attaches the user data to the peer of that user. Matched by user id, since the server reuses
    /// peer ids once a peer leaves.
    /// </summary>
    public void UpdateUserModel(int userId, UserModel? userModel)
    {
        var peer = Peers.FirstOrDefault(p => p.PeerData.UserId == userId);
        if (peer == null)
            return;

        peer.UpdateUserModel(userModel);
        // Their roles may have changed with them
        ApplyAccess(peer);

        // The name may have come or changed with them, so the peer moves to its place by it
        var oldIndex = Peers.IndexOf(peer);
        var newIndex = SortedIndexOf(peer);
        if (oldIndex != newIndex)
            Peers.Move(oldIndex, newIndex);
    }

    public void ApplyPlayback(int userId, PeerPlayback playback)
    {
        var peer = Peers.FirstOrDefault(p => p.PeerData.UserId == userId);

        peer?.ApplyPlayback(playback);
    }

    public void UpdateSpeaking(int userId, bool isSpeaking)
    {
        var peer = Peers.FirstOrDefault(p => p.PeerData.UserId == userId);

        if (peer != null)
            peer.IsSpeaking = isSpeaking;
    }

    public void UpdatePeerStatus(int userId, HybridSessionPeerState state)
    {
        var peer = Peers.FirstOrDefault(p => p.PeerData.UserId == userId);
        if (peer == null)
            return;

        peer.UpdatePeerStatus(state);
        // Being let in ends the decision
        ApplyAccess(peer);
    }

    public void UpdatePeerMicrophone(int userId, bool isMuted)
    {
        var peer = Peers.FirstOrDefault(p => p.PeerData.UserId == userId);

        peer?.UpdateMicrophoneMuted(isMuted);
    }

    public void UpdatePeerAfk(int userId, bool isAfk, string? reason)
    {
        var peer = Peers.FirstOrDefault(p => p.PeerData.UserId == userId);

        peer?.UpdateAfk(isAfk, reason);
    }

    public void UpdatePeerSound(int userId, bool isMuted)
    {
        var peer = Peers.FirstOrDefault(p => p.PeerData.UserId == userId);

        peer?.UpdateSoundMuted(isMuted);
    }

    public void UpdateScreenWatch(int userId, bool isWatching)
    {
        var peer = Peers.FirstOrDefault(p => p.PeerData.UserId == userId);

        if (peer != null)
            peer.IsWatchingScreen = isWatching;
    }

    public void UpdateCamera(int userId)
    {
        var peer = Peers.FirstOrDefault(p => p.PeerData.UserId == userId && !p.IsLeaving);

        if (peer != null)
            peer.IsWatchingCamera = _screenWatch.GetCamera(Model.Id, userId).IsWatched;
    }

    public void UpdateWatchBlocks(int userId)
    {
        if (Peers.FirstOrDefault(p => p.PeerData.UserId == userId && !p.IsLeaving) is { } peer)
            UpdateWatchBlocks(peer);
    }

    private void UpdateWatchBlocks(PeerVM peer) => peer.SetWatchBlocks(
        _screenWatch.GetBlock(Model.Id, peer.PeerData.UserId, MediaSourceType.Screen),
        _screenWatch.GetBlock(Model.Id, peer.PeerData.UserId, MediaSourceType.Camera));

    public void UpdatePeerListening(int userId, bool isListening) =>
        Peers.FirstOrDefault(p => p.PeerData.UserId == userId)?.UpdateListening(isListening);

    public void UpdatePeerCamera(int userId, bool isActive)
    {
        var peer = Peers.FirstOrDefault(p => p.PeerData.UserId == userId);

        peer?.UpdateCamera(isActive);
    }

    public void UpdatePeerScreenShare(int userId, bool isActive)
    {
        var peer = Peers.FirstOrDefault(p => p.PeerData.UserId == userId);

        peer?.UpdateScreenShare(isActive);
    }
}
