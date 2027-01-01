using System;
using Client.Application.Coordinator.Users;
using Client.Avalonia.Localization;
using Client.Core.Sessions.Hybrid;
using Client.Core.Users;
using Client.ViewModels.People;
using Client.ViewModels.Sessions.Hybrid;
using ReactiveUI;
using Client.Core.Media;
using Shared.Enums;
using Shared.Enums.User;
using Shared.Validation;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.List;

public sealed class PeerVM : ReactiveObject, IVolumeControl
{
    // Peer data
    public PeerModel PeerData { get; private set; }
    public UserModel? UserData { get; private set; }

    public string DisplayedName => UserData == null ? PeerData.UserId.ToString() : UserData.Username;

    /// <summary>A person or a bot: a bot gets an icon after its name.</summary>
    public UserKind Kind => UserData?.Kind ?? UserKind.User;

    public bool IsBanned => UserData?.State == UserState.Banned;
    public bool IsFrozen => UserData?.State == UserState.Suspended;

    public bool IsConnected => PeerData.State == HybridSessionPeerState.Connected;

    /// <summary>The user waits for the host to let them in.</summary>
    public bool IsWaiting => PeerData.State == HybridSessionPeerState.WaitingForApprove;

    public bool IsCurrentUser { get; }

    /// <summary>
    /// The peer is playing its leave animation and is removed from the list right after it.
    /// </summary>
    public bool IsLeaving
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The user turned their own microphone off.
    /// </summary>
    public bool IsMicrophoneMuted => PeerData.IsMicrophoneMuted;

    /// <summary>
    /// The user turned the sound of the session off and hears nobody.
    /// </summary>
    public bool IsDeafened => PeerData.IsSoundMuted;

    /// <summary>
    /// The user is away from the keyboard, which always means no microphone and no sound.
    /// </summary>
    public bool IsAfk => PeerData.IsAfk && !IsBlocked;

    /// <summary>The reason the away user gave, shown under their name; null without one.</summary>
    public string? AfkReason => IsAfk && !string.IsNullOrEmpty(PeerData.AfkReason) ? PeerData.AfkReason : null;

    /// <summary>AFK replaces the ordinary mute mark; a permission restriction always stays visible.</summary>
    public bool ShowsMicrophoneOff => !IsBlocked && (IsVoiceForbidden || (_hasMicrophoneState && IsMicrophoneMuted && !IsAfk));

    // Joining precedes capture startup; wait for a microphone event before showing an ordinary mute.
    private bool _hasMicrophoneState;

    public bool IsVoiceForbidden
    {
        get;
        set
        {
            if (field == value)
                return;
            if (value)
                _hasMicrophoneState = true;
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(ShowsMicrophoneOff));
            this.RaisePropertyChanged(nameof(MicrophoneIconKey));
        }
    }

    public string MicrophoneIconKey => IsVoiceForbidden ? "ForbiddenMicrophoneIcon" : "CrossedMicrophoneIcon";

    /// <summary>The sound mark shows only outside AFK, whose mark stands for it.</summary>
    public bool ShowsSoundOff => IsDeafened && !IsAfk && !IsBlocked;

    /// <summary>What the away user said about it, for the hint of the mark; the bare word without a reason.</summary>
    public string AfkHint => string.IsNullOrEmpty(PeerData.AfkReason)
        ? Strings.Get("peer.afk")
        : Strings.Format("peer.afk.reason", ("reason", PeerData.AfkReason));

    /// <summary>
    /// The user shows a screen right now.
    /// </summary>
    public bool IsSharingScreen => PeerData.IsScreenShareActive && !IsBlocked;

    /// <summary>
    /// We watch the screen of the user. Nobody's screen is received until it is asked for.
    /// </summary>
    public bool IsWatchingScreen
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The user shows a screen in the session we are in, so it can be watched from here.
    /// </summary>
    public bool CanWatchScreen => IsSharingScreen && IsInEnteredSession;

    /// <summary>
    /// The user has the camera on; everyone sees it, in the session or not.
    /// </summary>
    public bool IsCameraOn => PeerData.IsCameraActive && !IsBlocked;

    /// <summary>We show the camera of the user in the session.</summary>
    public bool IsWatchingCamera
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The camera can be shown or hidden from here: it is on in the session we are in.</summary>
    public bool CanWatchCamera => IsCameraOn && IsInEnteredSession;

    /// <summary>Why the screen of the user cannot be watched here; null when it can.</summary>
    public string? ScreenBlockText
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>Why the camera of the user cannot be shown here; null when it can.</summary>
    public string? CameraBlockText
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public void SetWatchBlocks((VideoWatchBlock Block, VideoCodec Codec) screen,
        (VideoWatchBlock Block, VideoCodec Codec) camera)
    {
        ScreenBlockText = MediaBlockMessages.Get(screen.Block, screen.Codec);
        CameraBlockText = MediaBlockMessages.Get(camera.Block, camera.Codec);
    }

    /// <summary>
    /// A bot receives media of the session (voices, cameras or a screen), as the server tells: the recording mark.
    /// Not shown for people, who receive the voices all the time.
    /// </summary>
    public bool ShowsListeningMark => PeerData.IsListening && Kind.IsBot() && !IsBlocked;

    /// <summary>
    /// The peer belongs to the session we are in.
    /// </summary>
    public bool IsInEnteredSession
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(SelfSession));
            this.RaisePropertyChanged(nameof(CanWatchScreen));
            this.RaisePropertyChanged(nameof(CanWatchCamera));
            this.RaisePropertyChanged(nameof(CanPoke));
            this.RaisePropertyChanged(nameof(CanShowConnectionStats));
            this.RaisePropertyChanged(nameof(ConnectionStats));
        }
    }

    private HybridSessionStatusBarVM? _sessionControls;

    /// <summary>The active session controls, available only on our own row.</summary>
    public HybridSessionStatusBarVM? SelfSession => IsCurrentUser && IsInEnteredSession ? _sessionControls : null;

    public void SetSessionControls(HybridSessionStatusBarVM? controls)
    {
        _sessionControls = controls;
        this.RaisePropertyChanged(nameof(SelfSession));
    }

    /// <summary>
    /// The statistics of how the streams of the user reach us, kept by the session we are in.
    /// </summary>
    public Func<PeerStatsVM>? GetConnectionStats { get; init; }

    /// <summary>Only another user of the session we are in sends us anything to measure.</summary>
    public bool CanShowConnectionStats => IsInEnteredSession && !IsCurrentUser && !IsBlocked && GetConnectionStats != null;

    /// <summary>
    /// The statistics of the user while <see cref="CanShowConnectionStats"/>, otherwise null: a
    /// session we are not in has none, and asking would keep empty ones for it.
    /// </summary>
    public PeerStatsVM? ConnectionStats => CanShowConnectionStats ? GetConnectionStats!() : null;

    /// <summary>
    /// The user speaks right now. Known only for the session we are in.
    /// </summary>
    public bool IsSpeaking
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    // Playback of this user, applied locally only
    public double Volume
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(VolumePercentText));
            this.RaisePropertyChanged(nameof(IsAmplified));
            PublishPlayback();
        }
    } = PeerPlayback.Default.Volume;

    // Linear gain shown as percent: 1.0 is 100%, the slider goes up to 200%
    public string VolumePercentText => $"{Math.Round(Volume * 100)}%";

    // Above 100% the sound is amplified past the original
    public bool IsAmplified => Math.Round(Volume * 100) > 100;

    public bool IsMuted
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(ShowsMutedMark));
            PublishPlayback();
        }
    }

    public ReactiveCommand<int, RxVoid> ViewProfileCommand { get; }

    /// <summary>Opens the direct chat with the peer; the menu offers it above the profile.</summary>
    public ReactiveCommand<int, RxVoid>? OpenDirectChatCommand { get; init; }

    public bool CanOpenDirectChat => !IsCurrentUser && !IsBlocked && OpenDirectChatCommand != null;

    public double MaxVolume => PeerPlayback.MaxVolume;

    /// <summary>
    /// The current user blocked them: a hand stands in place of the avatar, and nothing is told about their
    /// microphone, screen or camera, as none of it reaches us.
    /// </summary>
    public bool IsBlocked => Relations?.IsBlocked(PeerData.UserId) == true;

    /// <summary>There is a voice to set the volume of.</summary>
    public bool CanSetVolume => !IsCurrentUser && !IsBlocked;

    public bool ShowsMutedMark => IsMuted && !IsBlocked;

    /// <summary>Contacts and blocking for the menu; null where there are none.</summary>
    public RelationActions? Relations { get; init; }

    public bool CanAddContact => Relations?.CanAddContact(PeerData.UserId) == true;
    public bool CanBlock => Relations?.CanBlock(PeerData.UserId) == true;
    public bool CanUnblock => Relations?.CanUnblock(PeerData.UserId) == true;

    public void AddContact() => _ = Relations?.AddContact(PeerData.UserId);
    public void Block() => _ = Relations?.Block(PeerData.UserId, DisplayedName);
    public void Unblock() => _ = Relations?.Unblock(PeerData.UserId);

    /// <summary>The current user changed their contacts or blocked someone.</summary>
    public void RefreshRelation()
    {
        foreach (var property in RelationProperties)
            this.RaisePropertyChanged(property);
    }

    private static readonly string[] RelationProperties =
    [
        nameof(IsBlocked), nameof(CanSetVolume), nameof(ShowsMutedMark), nameof(CanAddContact), nameof(CanBlock),
        nameof(CanUnblock), nameof(IsAfk), nameof(AfkReason), nameof(ShowsMicrophoneOff), nameof(ShowsSoundOff),
        nameof(IsSharingScreen), nameof(CanWatchScreen), nameof(IsCameraOn), nameof(CanWatchCamera),
        nameof(ShowsListeningMark), nameof(CanPoke), nameof(CanShowConnectionStats), nameof(ConnectionStats),
        nameof(CanOpenDirectChat)
    ];

    private readonly IPeerPlaybackService _playbackService;
    private readonly Action<PeerVM> _toggleScreenWatch;
    private readonly Action<PeerVM> _kick;
    private readonly Action<PeerVM> _ban;
    private readonly Action<PeerVM, bool> _admit;
    private readonly Action<PeerVM, string?> _poke;

    // Set while the settings come from the service, so they are not sent back to it
    private bool _isApplyingPlayback;

    public PeerVM(PeerModel peerData, bool isCurrentUser, IPeerPlaybackService playbackService,
        ReactiveCommand<int, RxVoid> viewProfileCommand, Action<PeerVM> toggleScreenWatch, Action<PeerVM> kick,
        Action<PeerVM> ban, Action<PeerVM, bool> admit, Action<PeerVM, string?> poke, UserModel? userData = null)
    {
        _poke = poke;
        _toggleScreenWatch = toggleScreenWatch;
        _kick = kick;
        _ban = ban;
        _admit = admit;
        ViewProfileCommand = viewProfileCommand;
        PeerData = peerData.Copy();
        _hasMicrophoneState = peerData.State == HybridSessionPeerState.Connected;
        IsCurrentUser = isCurrentUser;
        UserData = userData;
        _playbackService = playbackService;

        ApplyPlayback(playbackService.Get(peerData.UserId, PeerAudioChannel.Voice));
    }

    /// <summary>
    /// Shows settings changed elsewhere: loaded from the storage or changed in another list.
    /// </summary>
    public void ApplyPlayback(PeerPlayback playback)
    {
        _isApplyingPlayback = true;

        try
        {
            Volume = playback.Volume;
            IsMuted = playback.IsMuted;
        }
        finally
        {
            _isApplyingPlayback = false;
        }
    }

    private void PublishPlayback()
    {
        if (_isApplyingPlayback || IsCurrentUser)
            return;

        _playbackService.Set(PeerData.UserId, PeerAudioChannel.Voice, new PeerPlayback(Volume, IsMuted));
    }

    public void ToggleMute()
    {
        IsMuted = !IsMuted;
    }

    /// <summary>
    /// Starts watching the screen of the user, or stops it.
    /// </summary>
    public void ToggleScreenWatch()
    {
        if (CanWatchScreen)
            _toggleScreenWatch(this);
    }

    /// <summary>Asks the session we are in to show the camera of the user or to hide it.</summary>
    public Action<PeerVM, bool>? CameraWatchAction { get; init; }

    /// <summary>
    /// Shows the camera of the user, or hides it.
    /// </summary>
    public void ToggleCameraWatch()
    {
        if (CanWatchCamera)
            CameraWatchAction?.Invoke(this, !IsWatchingCamera);
    }

    /// <summary>
    /// The roles of the current user, or hosting the session, let it remove this user. Never for ourselves.
    /// </summary>
    public bool CanKick
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The owner of the group whose call this is; a crown stands before the name.</summary>
    public bool IsOwner
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>In a group call, the current user owns the group and may take this member out of it.</summary>
    public bool CanRemoveFromGroup
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>Takes the member out of the group, after asking. Set for the peers of a group call.</summary>
    public Action<PeerVM>? RemoveFromGroupAction { get; set; }

    public void RemoveFromGroup()
    {
        if (CanRemoveFromGroup)
            RemoveFromGroupAction?.Invoke(this);
    }

    /// <summary>
    /// The roles of the current user let it move this user into another session. Never ourselves.
    /// </summary>
    public bool CanMove
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// Removes the user from the session. Offered only when <see cref="CanKick"/>.
    /// </summary>
    public void Kick()
    {
        if (CanKick)
            _kick(this);
    }

    /// <summary>
    /// The roles of the current user let it poke this user. Never ourselves.
    /// </summary>
    public bool IsPokeAllowed
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(CanPoke));
        }
    }

    /// <summary>Only a peer of the session we are in can be poked: the server wants both inside.</summary>
    public bool CanPoke => IsPokeAllowed && IsInEnteredSession && !IsBlocked;

    /// <summary>The message typed for the next poke; optional.</summary>
    public string PokeMessage
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(PokeMessageCounter));
        }
    } = string.Empty;

    /// <summary>How much of the message is typed, out of how much fits.</summary>
    public string PokeMessageCounter => $"{PokeMessage.Length}/{Limits.PokeMessageMaxLength}";

    /// <summary>Who is poked, at the head of the card.</summary>
    public string PokeTitle => Strings.Format("peer.poke.title", ("user", DisplayedName));

    /// <summary>
    /// Pokes the user with <see cref="PokeMessage"/>, which is cleared then. Offered only when <see cref="CanPoke"/>.
    /// </summary>
    public void Poke()
    {
        if (!CanPoke)
            return;

        _poke(this, string.IsNullOrWhiteSpace(PokeMessage) ? null : PokeMessage.Trim());
        PokeMessage = string.Empty;
    }

    /// <summary>We share a screen the viewers may draw on, so it is up to us whether this user does. Never ourselves.</summary>
    public bool CanForbidDrawing
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value && !IsCurrentUser);
    }

    /// <summary>We do not let the user draw on our screen.</summary>
    public bool IsDrawingForbidden
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>Asks the session we are in to forbid the user to draw on our screen, or to allow it again.</summary>
    public Action<PeerVM, bool>? ForbidDrawingAction { get; init; }

    /// <summary>Forbids the user to draw on our screen, or allows it again. Offered only when <see cref="CanForbidDrawing"/>.</summary>
    public void ToggleDrawing()
    {
        if (CanForbidDrawing)
            ForbidDrawingAction?.Invoke(this, !IsDrawingForbidden);
    }

    /// <summary>
    /// The roles of the current user let it ban this user from the coordinator. Never for ourselves.
    /// </summary>
    public bool CanBan
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// Bans the user from the coordinator, which takes it out of every session. Offered only when <see cref="CanBan"/>.
    /// </summary>
    public void Ban()
    {
        if (CanBan)
            _ban(this);
    }

    /// <summary>
    /// The user waits to be let in, and the roles of the current user, or hosting the session, let it decide.
    /// </summary>
    public bool CanApprove
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>Lets the waiting user in. Offered only when <see cref="CanApprove"/>.</summary>
    public void Approve()
    {
        if (CanApprove)
            _admit(this, true);
    }

    /// <summary>Turns the waiting user away, which takes them out. Offered only when <see cref="CanApprove"/>.</summary>
    public void Reject()
    {
        if (CanApprove)
            _admit(this, false);
    }

    public void UpdateUserModel(UserModel? userModel)
    {
        UserData = userModel;
        this.RaisePropertyChanged(nameof(DisplayedName));
        this.RaisePropertyChanged(nameof(Kind));
        this.RaisePropertyChanged(nameof(ShowsListeningMark));
        this.RaisePropertyChanged(nameof(IsBanned));
        this.RaisePropertyChanged(nameof(IsFrozen));
        this.RaisePropertyChanged(nameof(PokeTitle));
        this.RaisePropertyChanged(nameof(UserData));
    }

    public void UpdatePeerModel(PeerModel peerModel)
    {
        UpdatePeerStatus(peerModel.State);
        UpdateMicrophoneMuted(peerModel.IsMicrophoneMuted, isConfirmed: peerModel.State == HybridSessionPeerState.Connected);
        UpdateSoundMuted(peerModel.IsSoundMuted);
        UpdateAfk(peerModel.IsAfk, peerModel.AfkReason);
        UpdateScreenShare(peerModel.IsScreenShareActive);
        UpdateCamera(peerModel.IsCameraActive);
        UpdateListening(peerModel.IsListening);
        PeerData = peerModel.Copy();
        this.RaisePropertyChanged(nameof(PeerData));
    }

    public void UpdateMicrophoneMuted(bool isMuted, bool isConfirmed = true)
    {
        if (IsLeaving)
            return;
        var stateConfirmed = isConfirmed && !_hasMicrophoneState;
        _hasMicrophoneState |= isConfirmed;
        if (PeerData.IsMicrophoneMuted == isMuted && !stateConfirmed)
            return;
        PeerData.IsMicrophoneMuted = isMuted;
        this.RaisePropertyChanged(nameof(IsMicrophoneMuted));
        this.RaisePropertyChanged(nameof(ShowsMicrophoneOff));
    }

    public void UpdateSoundMuted(bool isMuted)
    {
        if (IsLeaving || PeerData.IsSoundMuted == isMuted)
            return;
        PeerData.IsSoundMuted = isMuted;
        this.RaisePropertyChanged(nameof(IsDeafened));
        this.RaisePropertyChanged(nameof(ShowsSoundOff));
    }

    public void UpdateAfk(bool isAfk, string? reason)
    {
        reason = isAfk ? reason : null;
        if (IsLeaving || (PeerData.IsAfk == isAfk && PeerData.AfkReason == reason))
            return;
        PeerData.IsAfk = isAfk;
        PeerData.AfkReason = isAfk ? reason : null;
        this.RaisePropertyChanged(nameof(IsAfk));
        this.RaisePropertyChanged(nameof(AfkHint));
        this.RaisePropertyChanged(nameof(AfkReason));
        this.RaisePropertyChanged(nameof(ShowsMicrophoneOff));
        this.RaisePropertyChanged(nameof(ShowsSoundOff));
    }

    public void UpdateScreenShare(bool isActive)
    {
        if (IsLeaving || PeerData.IsScreenShareActive == isActive)
            return;
        PeerData.IsScreenShareActive = isActive;
        this.RaisePropertyChanged(nameof(IsSharingScreen));
        this.RaisePropertyChanged(nameof(CanWatchScreen));
    }

    public void UpdateCamera(bool isActive)
    {
        if (IsLeaving || PeerData.IsCameraActive == isActive)
            return;
        PeerData.IsCameraActive = isActive;
        this.RaisePropertyChanged(nameof(IsCameraOn));
        this.RaisePropertyChanged(nameof(CanWatchCamera));
    }

    public void UpdateListening(bool isListening)
    {
        if (IsLeaving || PeerData.IsListening == isListening)
            return;
        PeerData.IsListening = isListening;
        this.RaisePropertyChanged(nameof(ShowsListeningMark));
    }

    public void UpdatePeerStatus(HybridSessionPeerState newState)
    {
        if (IsLeaving || PeerData.State == newState)
            return;
        PeerData.State = newState;

        // Without a transport the microphone is off, and the screen is gone with it
        if (newState != HybridSessionPeerState.Connected)
        {
            _hasMicrophoneState = IsVoiceForbidden;
            IsSpeaking = false;
            IsWatchingScreen = false;
            IsWatchingCamera = false;
            UpdateCamera(false);
            UpdateMicrophoneMuted(true, isConfirmed: false);
            UpdateSoundMuted(false);
            UpdateAfk(false, null);
            UpdateScreenShare(false);
        }

        this.RaisePropertyChanged(nameof(PeerData));
        this.RaisePropertyChanged(nameof(IsConnected));
        this.RaisePropertyChanged(nameof(IsWaiting));
        this.RaisePropertyChanged(nameof(ShowsMicrophoneOff));
    }
}
