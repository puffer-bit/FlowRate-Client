using Shared.Enums;
using Shared.Models.Media;
using Client.Core.Chat;
using Client.Core.Moderation;
using Client.Core.Sessions;
using Client.Core.Sessions.Hybrid;
using Client.Core.Users;

namespace Client.Core.Coordinator;

/// <summary>
/// Something the coordinator reported on its own, outside of a request.
/// </summary>
public abstract record CoordinatorEvent;

public sealed record ChatCallChangedEvent(Shared.Models.DataTransferObjects.ChatCallDTO Call) : CoordinatorEvent;

public sealed record BannedEvent(string? Reason) : CoordinatorEvent;

public sealed record ChatViewersChangedEvent(int ChatId, Guid SubscriptionId,
    IReadOnlyList<UserModel> Upserted, IReadOnlyList<int> Removed) : CoordinatorEvent;

/// <summary>
/// The server goes down: at <paramref name="At"/> as a warning, or now when it is null. The client reconnects on its
/// own for every reason but <see cref="ServerRestartReason.Shutdown"/>.
/// </summary>
public sealed record ServerRestartEvent(ServerRestartReason Reason, DateTimeOffset? At, string? Message) : CoordinatorEvent;

/// <summary>The announced restart is called off.</summary>
public sealed record ServerRestartCancelledEvent : CoordinatorEvent;

/// <summary>
/// The server removed this device from the account, from another device or the control panel, and closes the
/// connection.
/// </summary>
public sealed record DeviceEndedEvent(Shared.Enums.Auth.DeviceEndReason Reason) : CoordinatorEvent;

/// <summary>A device was added to the account of the current user, by them or by someone who should not have.</summary>
public sealed record DeviceAddedEvent(AccountDevice Device) : CoordinatorEvent;

/// <summary>A device of the account approved this new device, which is logged in now.</summary>
public sealed record DeviceLinkCompletedEvent(UserModel User, Guid DeviceId) : CoordinatorEvent;

/// <summary>A device of the account turned this new device away.</summary>
public sealed record DeviceLinkDeclinedEvent : CoordinatorEvent;

/// <summary>
/// The settings of the coordinator were changed and applied, from the control panel or by a user.
/// </summary>
public sealed record CoordinatorReconfiguredEvent(CoordinatorSessionModel Coordinator) : CoordinatorEvent;

/// <summary>
/// A role was created, changed, moved or deleted, from the control panel or by a user. Carries all roles,
/// lowest first.
/// </summary>
public sealed record RolesChangedEvent(IReadOnlyList<RoleModel> Roles) : CoordinatorEvent;

/// <summary>
/// Round trip of the last heartbeat ping answered by the server.
/// </summary>
public sealed record ServerRoundTripMeasuredEvent(TimeSpan RoundTrip) : CoordinatorEvent;

/// <summary>
/// A user of the coordinator changed, for example renamed themselves.
/// </summary>
public sealed record UserUpdatedEvent(UserModel User) : CoordinatorEvent;

/// <summary>A user of the coordinator was deleted.</summary>
public sealed record UserDeletedEvent(int UserId) : CoordinatorEvent;

/// <summary>The current user added or blocked somebody, or took it back, on any of their devices.</summary>
public sealed record UserRelationChangedEvent(UserRelation Relation) : CoordinatorEvent;

/// <summary>A new report, or one that changed; only those who manage reports hear of it.</summary>
public sealed record ReportChangedEvent(Report Report) : CoordinatorEvent;

/// <summary>A user connected or disconnected; carries how many are connected now.</summary>
public sealed record OnlineUsersChangedEvent(int ConnectedUsersCount) : CoordinatorEvent;

public sealed record SessionAddedEvent(SessionModel Session) : CoordinatorEvent;

public sealed record SessionReconfiguredEvent(SessionModel Session) : CoordinatorEvent;

public sealed record SessionDeletedEvent(int SessionId, SessionType SessionType) : CoordinatorEvent;

/// <summary>
/// The order of the sessions or their categories changed.
/// </summary>
public sealed record SessionLayoutChangedEvent(SessionLayout Layout) : CoordinatorEvent;

/// <param name="Message">The message as the server sent it, so <see cref="ChatMessageModel.IsMine"/> is not set yet.</param>
public sealed record ChatMessageAddedEvent(int ChatId, ChatMessageModel Message) : CoordinatorEvent;

/// <inheritdoc cref="ChatMessageAddedEvent"/>
public sealed record ChatMessageEditedEvent(int ChatId, ChatMessageModel Message) : CoordinatorEvent;

/// <param name="Revision">The revision of the chat the deletion took.</param>
public sealed record ChatMessageDeletedEvent(int ChatId, int MessageId, long Revision) : CoordinatorEvent;

public sealed record ChatUserTypingEvent(int ChatId, int UserId, bool IsTyping) : CoordinatorEvent;

/// <summary>
/// The read position of the user moved in a chat, on this device or on another one.
/// </summary>
public sealed record ChatReadStateChangedEvent(ChatReadState State) : CoordinatorEvent;

/// <summary>Another member of a direct chat or a group read further.</summary>
public sealed record ChatPeerReadEvent(ChatPeerRead Read) : CoordinatorEvent;

/// <summary>
/// A change of the SFU node a hybrid session runs on.
/// </summary>
public abstract record HybridSessionNodeEvent(int SessionId) : CoordinatorEvent;

/// <summary>
/// The session lost its SFU node and waits for one, or got one again. The peers stay in the session meanwhile.
/// </summary>
public sealed record SessionNodeStateChangedEvent(int SessionId, HybridSessionNodeState State)
    : HybridSessionNodeEvent(SessionId);

/// <summary>
/// The server dropped what the SFU held for the session: it moved to another node, or its node came back.
/// The peers have to rejoin.
/// </summary>
public sealed record SessionNodeReplacedEvent(int SessionId) : HybridSessionNodeEvent(SessionId);

/// <summary>
/// A change of one peer of a hybrid session.
/// </summary>
public abstract record HybridSessionPeerEvent(int SessionId, int UserId) : CoordinatorEvent;

/// <param name="MovedFromSessionId">
/// Set when someone moved the peer here from another session: the server keeps its place, and the peer is
/// announced again once its client actually joins.
/// </param>
public sealed record PeerJoinedEvent(int SessionId, PeerModel Peer, int? MovedFromSessionId = null)
    : HybridSessionPeerEvent(SessionId, Peer.UserId);

public record PeerLeftEvent(int SessionId, int UserId) : HybridSessionPeerEvent(SessionId, UserId);

/// <summary>
/// Another user or the server (without an initiator) removed the peer from the session.
/// Everything that handles a peer leaving handles it too.
/// </summary>
public sealed record PeerKickedEvent(int SessionId, int UserId, int? InitiatorUserId, string? Reason)
    : PeerLeftEvent(SessionId, UserId);

/// <summary>
/// Another user moved the peer out of the session into <paramref name="TargetSessionId"/>, where the server keeps a
/// place for it. Everything that handles a peer leaving handles it too.
/// </summary>
public sealed record PeerMovedOutEvent(int SessionId, int UserId, int TargetSessionId, int? InitiatorUserId)
    : PeerLeftEvent(SessionId, UserId);

/// <summary>
/// The host or a user who approves members turned away a peer waiting to be let in, which takes it out of the session.
/// </summary>
public sealed record PeerRejectedEvent(int SessionId, int UserId, int? InitiatorUserId)
    : PeerLeftEvent(SessionId, UserId);

public sealed record PeerStateChangedEvent(int SessionId, int UserId, HybridSessionPeerState State)
    : HybridSessionPeerEvent(SessionId, UserId);

public sealed record PeerMicrophoneMuteChangedEvent(int SessionId, int UserId, bool IsMuted)
    : HybridSessionPeerEvent(SessionId, UserId);

public sealed record PeerSoundMuteChangedEvent(int SessionId, int UserId, bool IsMuted)
    : HybridSessionPeerEvent(SessionId, UserId);

/// <param name="Reason">What the user said about being away; null when back or when they gave none.</param>
public sealed record PeerAfkChangedEvent(int SessionId, int UserId, bool IsAfk, string? Reason)
    : HybridSessionPeerEvent(SessionId, UserId);

/// <summary>The server started or stopped sending the peer media of the session.</summary>
public sealed record PeerListeningChangedEvent(int SessionId, int UserId, bool IsListening)
    : HybridSessionPeerEvent(SessionId, UserId);

/// <summary>Someone poked us; <paramref name="UserId"/> is always the current user.</summary>
public sealed record PeerPokedEvent(int SessionId, int UserId, int InitiatorUserId, string? Message)
    : HybridSessionPeerEvent(SessionId, UserId);

/// <param name="HasAudio">The share carries the sound of the shared application or system.</param>
/// <param name="Stream">How the picture is sent; its codec is Undefined from older servers.</param>
public sealed record PeerScreenShareStartedEvent(int SessionId, int UserId, bool HasAudio = false,
    Shared.Models.Media.VideoStreamInfo? Stream = null)
    : HybridSessionPeerEvent(SessionId, UserId);

/// <summary>
/// The camera of the peer is on; told to everyone. Its track comes once asked for, or on its own from a server
/// without cameras on request.
/// </summary>
/// <param name="Stream">How the picture is sent; its codec is Undefined from older servers.</param>
public sealed record PeerCameraStartedEvent(int SessionId, int UserId,
    Shared.Models.Media.VideoStreamInfo? Stream = null)
    : HybridSessionPeerEvent(SessionId, UserId);

/// <summary>The peer started or stopped watching another peer's screen share.</summary>
public sealed record PeerScreenShareWatchChangedEvent(int SessionId, int UserId, int SharerUserId, bool IsWatching)
    : HybridSessionPeerEvent(SessionId, UserId);

/// <summary>The viewers of the screen the peer shares may draw on it, or may not any more.</summary>
public sealed record PeerScreenDrawingChangedEvent(int SessionId, int UserId, bool IsAllowed)
    : HybridSessionPeerEvent(SessionId, UserId);

/// <summary>The peer who shares a screen forbade us to draw on it, or allowed it again.</summary>
public sealed record PeerScreenDrawingForbiddenEvent(int SessionId, int UserId, bool IsForbidden)
    : HybridSessionPeerEvent(SessionId, UserId);

/// <summary>
/// Somebody else drew on a shared screen that we watch or share. Not an event of a peer: it comes many times a second,
/// and only whoever shows the lines needs it.
/// </summary>
public sealed record ScreenDrawnEvent(int SessionId, int SharerUserId, int UserId, ScreenStrokePart Part)
    : CoordinatorEvent;

/// <summary>
/// The peer started sending a track: a microphone, a camera or a screen.
/// </summary>
public sealed record PeerTrackStartedEvent(int SessionId, int UserId, InboundTrack Track)
    : HybridSessionPeerEvent(SessionId, UserId);

/// <param name="IsRestarting">A screen share that starts again at once, in another codec.</param>
public sealed record PeerTrackStoppedEvent(int SessionId, int UserId, MediaType MediaType, MediaSourceType SourceType,
    bool IsRestarting = false)
    : HybridSessionPeerEvent(SessionId, UserId);
