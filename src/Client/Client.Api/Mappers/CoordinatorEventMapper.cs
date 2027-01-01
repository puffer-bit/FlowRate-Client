using Shared.Enums;
using Shared.Models;
using Shared.Models.Notifications.CoordinatorInfo;
using Shared.Models.Notifications.Heartbeat;
using Shared.Models.Notifications.SessionInfo;
using Shared.Models.Media;
using Client.Core.Chat;
using Client.Core.Coordinator;

namespace Client.Api.Mappers;

internal static class CoordinatorEventMapper
{
    /// <summary>
    /// Translates a message the coordinator sent on its own.
    /// </summary>
    /// <returns>The event, or null for a message the client does not react to yet.</returns>
    public static CoordinatorEvent? ToEvent(this BaseMessage message) => message switch
    {
        ChatCallChangedNotification call => new ChatCallChangedEvent(call.Call),
        ServerRestartNotification restart => new ServerRestartEvent(restart.Reason, restart.At, restart.Message),
        ServerRestartCancelledNotification => new ServerRestartCancelledEvent(),
        CoordinatorUserBannedNotification banned => new BannedEvent(banned.Reason),
        AccountDeviceEndedNotification ended => new DeviceEndedEvent(ended.Reason),
        AccountDeviceAddedNotification added => new DeviceAddedEvent(added.Device.ToModel()),
        DeviceLinkCompletedNotification completed => new DeviceLinkCompletedEvent(completed.User.ToModel(), completed.DeviceId),
        DeviceLinkDeclinedNotification => new DeviceLinkDeclinedEvent(),

        CoordinatorReconfiguredNotification reconfigured =>
            new CoordinatorReconfiguredEvent(reconfigured.Coordinator.ToModel()),
        CoordinatorUserUpdatedNotification updated => new UserUpdatedEvent(updated.User.ToModel()),
        // Brings the status of the user; the client knows of users only by their updates
        CoordinatorUserConnectedNotification connected => new UserUpdatedEvent(connected.User.ToModel()),
        CoordinatorUserDeletedNotification deleted => new UserDeletedEvent(deleted.UserId),
        CoordinatorUserRelationChangedNotification changed => new UserRelationChangedEvent(changed.Relation.ToModel()),
        CoordinatorReportChangedNotification changed => new ReportChangedEvent(changed.Report.ToModel()),
        CoordinatorOnlineUsersChangedNotification changed => new OnlineUsersChangedEvent(changed.ConnectedUsersCount),
        // CoordinatorPermissionsChangedNotification is left out: permissions follow from the roles every client has
        CoordinatorRolesChangedNotification changed => new RolesChangedEvent(changed.Roles.ToModels()),

        HybridSessionCreatedNotification created => new SessionAddedEvent(created.Session.ToModel()),
        HybridSessionReconfiguredNotification reconfigured => new SessionReconfiguredEvent(reconfigured.Session.ToModel()),
        HybridSessionDeletedNotification deleted => new SessionDeletedEvent(deleted.SessionId, SessionType.Hybrid),

        ChatSessionCreatedNotification created => new SessionAddedEvent(created.Session.ToModel()),
        ChatSessionReconfiguredNotification reconfigured => new SessionReconfiguredEvent(reconfigured.Session.ToModel()),
        ChatSessionDeletedNotification deleted => new SessionDeletedEvent(deleted.SessionId, SessionType.Chat),
        SessionLayoutChangedNotification changed => new SessionLayoutChangedEvent(changed.Layout.ToModel()),

        ChatSessionMessageAddedNotification added => new ChatMessageAddedEvent(added.ChatId, added.Message.ToModel()),
        ChatSessionMessageEditedNotification edited => new ChatMessageEditedEvent(edited.ChatId, edited.Message.ToModel()),
        ChatSessionMessageDeletedNotification deleted => new ChatMessageDeletedEvent(deleted.ChatId, deleted.MessageId, deleted.Revision),
        ChatSessionUserTypingNotification typing => new ChatUserTypingEvent(typing.ChatId, typing.UserId, typing.IsTyping),
        ChatViewersChangedNotification changed => new ChatViewersChangedEvent(changed.ChatId,
            changed.SubscriptionId, changed.Upserted.Select(user => user.ToModel()).ToList(), changed.Removed),
        ChatReadStateChangedNotification readChanged => new ChatReadStateChangedEvent(readChanged.State.ToModel()),
        ChatPeerReadNotification peerRead => new ChatPeerReadEvent(new ChatPeerRead(peerRead.ChatId,
            peerRead.ReaderUserId, peerRead.LastReadMessageId,
            peerRead.ReadAt)),

        HybridSessionStateChangedNotification changed => new SessionNodeStateChangedEvent(changed.SessionId, changed.State),
        HybridSessionSFUNodeChangedNotification changed => new SessionNodeReplacedEvent(changed.SessionId),
        HybridSessionSFUNodeConnectionChangedNotification { IsConnected: true } connected =>
            new SessionNodeReplacedEvent(connected.SessionId),

        HybridSessionPeerJoinedNotification joined =>new PeerJoinedEvent(joined.SessionId, joined.Peer.ToModel()),
        HybridSessionPeerLeftNotification left => new PeerLeftEvent(left.SessionId, left.UserId),
        HybridSessionPeerMovedOutNotification moved =>
            new PeerMovedOutEvent(moved.SessionId, moved.UserId, moved.TargetSessionId, moved.InitiatorUserId),
        HybridSessionPeerMovedInNotification moved =>
            new PeerJoinedEvent(moved.SessionId, moved.Peer.ToModel(), moved.SourceSessionId),
        // Without an initiator and a reason the server deleted the session, which is announced on its own;
        // with a reason the server removed the peer itself
        HybridSessionPeerKickedNotification { InitiatorUserId: null, Reason: null } kicked =>
            new PeerLeftEvent(kicked.SessionId, kicked.UserId),
        HybridSessionPeerKickedNotification kicked =>
            new PeerKickedEvent(kicked.SessionId, kicked.UserId, kicked.InitiatorUserId, kicked.Reason),
        HybridSessionPeerRejectedNotification rejected =>
            new PeerRejectedEvent(rejected.SessionId, rejected.UserId, rejected.InitiatorUserId),
        HybridSessionPeerStateChangedNotification changed =>
            new PeerStateChangedEvent(changed.SessionId, changed.UserId, changed.State),

        HybridSessionPeerMicrophoneMuteChangedNotification changed =>
            new PeerMicrophoneMuteChangedEvent(changed.SessionId, changed.UserId, changed.IsMuted),
        HybridSessionPeerSoundMuteChangedNotification changed =>
            new PeerSoundMuteChangedEvent(changed.SessionId, changed.UserId, changed.IsMuted),
        HybridSessionPeerAfkChangedNotification changed =>
            new PeerAfkChangedEvent(changed.SessionId, changed.UserId, changed.IsAfk,
                changed.IsAfk ? changed.Reason : null),
        HybridSessionPeerListeningChangedNotification changed =>
            new PeerListeningChangedEvent(changed.SessionId, changed.UserId, changed.IsListening),
        HybridSessionPeerPokedNotification poked =>
            new PeerPokedEvent(poked.SessionId, poked.UserId, poked.InitiatorUserId, poked.Message),

        HybridSessionPeerMediaChangedNotification { IsActive: true, Inbound: { } inbound } started =>
            new PeerTrackStartedEvent(started.SessionId, started.UserId, inbound.ToModel()),
        HybridSessionPeerMediaChangedNotification { IsActive: true, Source: MediaSourceType.Screen } started =>
            new PeerScreenShareStartedEvent(started.SessionId, started.UserId, started.HasAudio,
                started.Stream ?? new() { Profile = started.Profile }),
        HybridSessionPeerMediaChangedNotification { IsActive: true, Source: MediaSourceType.Camera } started =>
            new PeerCameraStartedEvent(started.SessionId, started.UserId,
                started.Stream ?? new() { Profile = started.Profile }),
        HybridSessionPeerMediaChangedNotification { IsActive: false } stopped =>
            new PeerTrackStoppedEvent(stopped.SessionId, stopped.UserId,
                stopped.Source == MediaSourceType.Microphone ? MediaType.Audio : MediaType.Video, stopped.Source,
                stopped.IsRestarting),
        HybridSessionPeerScreenShareWatchChangedNotification changed =>
            new PeerScreenShareWatchChangedEvent(changed.SessionId, changed.UserId, changed.SharerUserId,
                changed.IsWatching),
        HybridSessionScreenDrawingChangedNotification changed =>
            new PeerScreenDrawingChangedEvent(changed.SessionId, changed.SharerUserId, changed.IsAllowed),
        HybridSessionScreenDrawingForbiddenNotification changed =>
            new PeerScreenDrawingForbiddenEvent(changed.SessionId, changed.SharerUserId, changed.IsForbidden),
        HybridSessionDrawnNotification drawn =>
            new ScreenDrawnEvent(drawn.SessionId, drawn.SharerUserId, drawn.UserId, drawn.ToPart()),

        _ => null
    };
}
