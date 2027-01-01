using Shared.Models.Media;
using Shared.Permissions;
using Shared.Enums;
using Shared.Enums.User;
using Client.Core.Chat;
using Client.Core.Moderation;
using Client.Core.Coordinator;
using Client.Core.Push;
using Client.Core.Sessions;
using Client.Core.Sessions.Hybrid;
using Client.Core.Users;

namespace Client.Application.Ports;

/// <summary>
/// Connection to one coordinator. Speaks the wire protocol and hands out client models only.
/// </summary>
public interface ICoordinatorGateway : IDisposable
{
    Task<Shared.Models.DataTransferObjects.ChatCallDTO> ChangeChatCall(int chatId, Guid callId,
        Shared.Models.DataTransferObjects.ChatCallAction action, int? targetUserId);

    /// <summary>
    /// Raised for everything the coordinator reports on its own. Raised on the transport thread.
    /// </summary>
    event Action<CoordinatorEvent>? EventReceived;

    /// <summary>
    /// Raised once when an open connection breaks: the socket dropped, the server closed it or the
    /// heartbeats stopped. Requests still waiting fail with a <see cref="TimeoutException"/>.
    /// Not raised for a disconnect asked for through <see cref="DisconnectWebSocketAsync"/>.
    /// </summary>
    event Action<string>? ConnectionLost;
    
    // Init methods
    /// <param name="trustedFingerprint">
    /// SHA-256 of a certificate the user trusted for this address. Accepted even when the system
    /// cannot verify it; any other unverified certificate fails the connection with
    /// <see cref="TransportConnectResult.RejectedCertificate"/> set.
    /// </param>
    /// <param name="cancellationToken">Gives up a connection that is still being opened.</param>
    /// <exception cref="OperationCanceledException">Canceled before the connection was open.</exception>
    Task<TransportConnectResult> ConnectWebSocketAsync(
        string address, 
        int port,
        string? trustedFingerprint,
        CancellationToken cancellationToken = default);

    /// <param name="isLost">
    /// The connection no longer answers: it is dropped at once, without waiting for the server to take the close.
    /// </param>
    Task DisconnectWebSocketAsync(bool isLost = false);

    /// <summary>
    /// Asks the server for an answer out of turn, when there is a reason to doubt the connection
    /// and the heartbeat would take too long to notice.
    /// </summary>
    /// <returns>False when no answer came in <paramref name="timeout"/> or the connection is gone.</returns>
    Task<bool> CheckConnectionAsync(TimeSpan timeout);
    
    // Requests: each fails with a RequestFailedException when the server answers with an error, and with a
    // TimeoutException when no answer comes
    /// <summary>The challenge a device or the recovery key signs, and the coordinator it is signed for.</summary>
    Task<(string Nonce, string CoordinatorId)> GetLoginChallengeAsync();

    /// <param name="serverPassword">The password of the server, not of the user.</param>
    /// <returns>
    /// <see cref="Shared.Enums.Auth.AuthResult.SecondStageRequired"/> with the challenge set for a login by username,
    /// or one of the earlier protocol, whose user has factors; <see cref="FinishLoginAsync"/> completes the login then.
    /// </returns>
    Task<AuthenticationResult> LoginAsync(string? serverPassword, Shared.Models.DataTransferObjects.LoginMethodDTO method);

    /// <summary>
    /// The second login stage: the password and the one-time code of the user, each when the challenge asks for it.
    /// A wrong answer may be tried again until the server closes the connection.
    /// </summary>
    Task<AuthenticationResult> FinishLoginAsync(string? password, string? twoFactorCode);

    /// <summary>
    /// Asks to be added by a device of an account; the code is what this device shows. The completion arrives as a
    /// <see cref="Client.Core.Coordinator.DeviceLinkCompletedEvent"/> or <see cref="Client.Core.Coordinator.DeviceLinkDeclinedEvent"/>.
    /// </summary>
    Task<Coordinator.DeviceLinkCode> StartDeviceLinkAsync(string? serverPassword,
        Shared.Models.DataTransferObjects.NewDeviceDTO newDevice);

    // The login of the current user: each change answers with what the user has now
    Task<AccountSecurity> GetAccountSecurity();

    /// <summary>The devices of the account, the latest used first.</summary>
    Task<IReadOnlyList<AccountDevice>> GetAccountDevices();

    /// <summary>Removes a device, or every one but this when <paramref name="deviceId"/> is null; answers with the rest.</summary>
    Task<IReadOnlyList<AccountDevice>> RevokeAccountDevice(Guid? deviceId);

    /// <summary>Removes this device from the account; the server closes the connection after the answer.</summary>
    Task LogoutAsync();

    /// <summary>Deletes the account of the current user; the server closes the connection after the answer.</summary>
    Task DeleteAccountAsync(AccountProof proof);

    Task<DeviceLinkInfo> GetDeviceLinkInfo(string code);

    Task ApproveDeviceLink(string code, bool approve);

    /// <summary>Gives the account the recovery keys of a new phrase.</summary>
    Task ResetRecoveryKeys(AccountProof proof, Shared.Models.DataTransferObjects.RecoveryKeysDTO keys);

    /// <summary>Sets the password of the current user, or removes it when <paramref name="newPassword"/> is null.</summary>
    Task<AccountSecurity> SetAccountPassword(AccountProof proof,
        string? newPassword);

    /// <summary>Offers a new secret for an authenticator app; codes are on once <see cref="EnableTwoFactor"/> confirms it.</summary>
    Task<TwoFactorSetup> SetupTwoFactor(AccountProof proof);
    Task<AccountSecurity> EnableTwoFactor(string code);
    Task<AccountSecurity> DisableTwoFactor(AccountProof proof);
    Task<AccountSecurity> DeletePasskey(AccountProof proof, int passkeyId);
    Task<CoordinatorSessionModel?> GetCoordinatorInfo();

    /// <summary>The stored settings of the coordinator and the SFU nodes they may name.</summary>
    Task<CoordinatorSettingsSnapshot> GetCoordinatorSettings();

    /// <summary>
    /// Replaces the settings of the coordinator, unless they were changed after <paramref name="expectedRevision"/>.
    /// Connected clients hear of a saved change through <see cref="CoordinatorReconfiguredEvent"/>.
    /// </summary>
    /// <returns>The settings as they were saved.</returns>
    Task<CoordinatorSettingsModel> UpdateCoordinatorSettings(CoordinatorSettingsUpdate update,
        long expectedRevision);
    /// <summary>The roles of the coordinator, lowest first, and what the current user may do.</summary>
    Task<IReadOnlyList<RoleModel>> GetRoles();

    Task<RoleModel> CreateRole(RoleChange change);

    Task<RoleModel> UpdateRole(int roleId, RoleChange change,
        long expectedRevision);

    Task DeleteRole(int roleId);

    /// <param name="roleIds">Every role but the everyone role, lowest first.</param>
    Task<IReadOnlyList<RoleModel>> ReorderRoles(IReadOnlyList<int> roleIds);

    /// <returns>The roles the user has afterwards.</returns>
    Task<IReadOnlyList<int>> SetUserRole(int userId, int roleId, bool has);

    Task<UserModel?> GetUserInfo(int userId);
    /// <summary>The users the server knows, a deleted one missing; null when the server refused.</summary>
    Task<Dictionary<int, UserModel>?> GetUsersInfo(List<int> userId);
    /// <summary>Users whose name matches the query, the best matches first; empty on a failure.</summary>
    Task<List<UserModel>> SearchUsers(string query, int limit);

    /// <summary>The contacts and the blocked users of the current user.</summary>
    Task<IReadOnlyList<UserRelation>> GetUserRelations();
    Task<UserRelation> SetContact(int userId, bool isContact);
    Task<UserRelation> SetBlocked(int userId, bool isBlocked);

    Task ReportMessage(int chatId, int messageId, ReportReason reason, string? comment);
    Task ReportUser(int userId, ReportReason reason, string? comment);

    /// <summary>The open reports and the last closed ones, for those who manage reports.</summary>
    Task<IReadOnlyList<Report>> GetReports();
    Task<Report> SetReportClosed(int reportId, bool isClosed);
    Task<Report> DeleteReportedMessage(int reportId);

    /// <summary>Every user of the coordinator but the system one, by name.</summary>
    Task<IReadOnlyList<UserModel>> GetAllUsers();

    Task<IReadOnlyList<UserModel>> SetChatViewersSubscription(int chatId, Guid subscriptionId, bool subscribe);
    /// <summary>Renames the given user, or the current one when <paramref name="userId"/> is null.</summary>
    Task<UserModel> ChangeUsername(string username, int? userId = null);

    /// <summary>
    /// Puts a finished avatar upload on the profile of the user, or takes the avatar off when
    /// <paramref name="uploadId"/> is null. The user is the current one when <paramref name="userId"/> is null.
    /// </summary>
    Task<UserModel> SetAvatar(string? uploadId, int? userId = null);

    /// <summary>Sets the status of the current user.</summary>
    Task<UserModel> SetStatus(UserStatus status);

    /// <summary>Sets how long this device has gone without input.</summary>
    Task SetIdleLevel(IdleLevel level);

    /// <summary>Freezes another user, until reinstated or until <paramref name="until"/>, or reinstates them.</summary>
    /// <returns>The user as the server has them now.</returns>
    Task<UserModel> SetUserFrozen(int userId, bool isFrozen, DateTimeOffset? until = null);
    Task<UserModel> BanUser(int userId, BanKind kind, string? reason = null, DateTimeOffset? expiresAt = null, string? address = null);
    Task<System.Collections.Generic.IReadOnlyList<Shared.Models.DataTransferObjects.BanDTO>> GetBans();
    Task RevokeBan(Guid banId);
    Task DeleteUser(int userId);

    /// <summary>The bots of the server, debug ones too.</summary>
    Task<System.Collections.Generic.IReadOnlyList<UserModel>> GetBots();

    /// <summary>Makes a bot owned by the current user, with its first login code.</summary>
    Task<(UserModel Bot, Shared.Models.DataTransferObjects.BotLoginCodeDTO LoginCode)> CreateBot(string username,
        bool isDebug);

    /// <summary>
    /// A new login code for a bot; with <paramref name="endDevices"/> its devices end and it is disconnected.
    /// </summary>
    Task<Shared.Models.DataTransferObjects.BotLoginCodeDTO> NewBotLoginCode(int botId, bool endDevices);

    Task DeleteBot(int botId);
    Task<string?> RegisterPushToken(string token, PushPlatform platform, PushKey key);
    Task UnregisterPushToken(string token);
    Task<SessionModel> GetSessionInfo(int sessionId);
    Task<(IDictionary<int, SessionModel> Sessions, SessionLayout Layout)> GetAllSessions();
    Task<SessionModel> CreateConversation(NewSessionModel session) => throw new NotSupportedException();

    Task CreateSession(NewSessionModel newSession);

    /// <summary>
    /// Changes of the session layout. The new layout itself comes to every client, this one too,
    /// through the layout notification.
    /// </summary>
    Task<int> CreateSessionCategory(string name);
    Task RenameSessionCategory(int categoryId, string name);
    Task DeleteSessionCategory(int categoryId);
    Task MoveSession(int sessionId, int? categoryId, int index);
    Task MoveSessionCategory(int categoryId, int index);

    Task<Dictionary<int, PeerModel>> GetAllHybridSessionPeers(
        int sessionId);
    Task ConnectHybridSessionTransport(int sessionId,
        DtlsParameters dtlsParameters);

    Task<TransportParameters?> JoinHybridSession(int sessionId,
        string clientEpoch, bool isCameraOnDemand, IReadOnlyList<Shared.Enums.WebRTC.WebRTCVideoCodecs>? decodedCodecs,
        Shared.Models.Media.InboundStreamSettings receiveSettings);
    Task<OutboundTrack> StartVideoShareInHybridSession(int sessionId, OutboundOffer offer);
    Task StopVideoShareInHybridSession(int sessionId);
    Task<OutboundTrack> StartVoiceShareInHybridSession(int sessionId, OutboundOffer offer);
    Task StopVoiceShareInHybridSession(int sessionId);
    /// <param name="offer">The picture as our offer has it; the producers take its SSRCs and payload types.</param>
    /// <param name="audioOffer">The sound of the shared application or system, null for none.</param>
    Task<ScreenShareOutbounds> StartScreenShareInHybridSession(int sessionId,
        OutboundOffer offer, OutboundOffer? audioOffer);
    Task StopScreenShareInHybridSession(int sessionId, bool isRestarting);
    Task<ScreenShareInbounds?> SetVideoWatchInHybridSession(int sessionId,
        int userId, MediaSourceType source, bool isWatching);
    Task ResumeInboundsInHybridSession(int sessionId, IReadOnlyList<string> inboundIds);
    Task SetMicrophoneMuteInHybridSession(int sessionId, bool isMuted);
    Task SetSoundMuteInHybridSession(int sessionId, bool isMuted);
    Task SetAfkInHybridSession(int sessionId, bool isAfk, string? reason);
    Task SetScreenDrawingInHybridSession(int sessionId, bool isAllowed, IReadOnlyCollection<int> forbiddenUserIds);
    /// <summary>Sends the points and waits for nothing: they are gone when there is no connection.</summary>
    void DrawInHybridSession(int sessionId, int sharerUserId, ScreenStrokePart part);
    Task SetMediaSubscriptionInHybridSession(int sessionId, bool voices, bool cameras);
    Task PokeInHybridSession(int sessionId, int userId, string? message);
    Task ChangeGroup(int sessionId, string name, int[] memberIds, int ownerId)
        => throw new NotSupportedException();
    Task LeaveGroup(int sessionId) => throw new NotSupportedException();
    Task SetGroupAvatar(int sessionId, string? uploadId) => throw new NotSupportedException();

    Task DeleteSession(int sessionId);

    /// <summary>
    /// The messages come as the server sent them, so <see cref="ChatMessageModel.IsMine"/> is not set.
    /// </summary>
    Task<ChatHistoryPage> RequestChatHistoryPage(int sessionId,
        int? beforeMessageId,
        int take);

    /// <inheritdoc cref="RequestChatHistoryPage"/>
    Task<ChatChanges> RequestChatChanges(int sessionId,
        long afterRevision,
        int take);
    Task<ChatMessageModel> RequestChatMessage(int sessionId,
        int messageId);
    Task SetChatTyping(int sessionId, bool isTyping);

    /// <returns>The stored message; null from servers that do not send it back.</returns>
    Task<ChatMessageModel?> SendChatMessage(int sessionId,
        NewChatMessage newMessage);
    Task<ChatMessageModel?> ForwardChatMessage(int chatId, int sourceChatId, int messageId, Guid clientMessageId);
    Task DeleteChatMessage(int sessionId,
        int messageId);
    Task<ChatHistoryPage> RequestChatPinnedMessages(int chatId);
    Task<ChatHistoryWindow> RequestChatHistoryWindow(int chatId, int messageId,
        Shared.Models.Requests.SessionActions.ChatSession.ChatHistoryDirection direction, int take);
    Task SetMessagePinned(int chatId, int messageId, bool pinned);

    Task SetMessageReaction(int sessionId, int messageId, string emoji, bool isAdded);
    /// <param name="isLinkPreviewDisabled">Turns the preview of the link off or on; null leaves it as it was.</param>
    Task EditChatMessage(int sessionId,
        int messageId,
        string text,
        bool? isLinkPreviewDisabled);

    /// <summary>The preview of an address being typed, or null when its page has nothing to show.</summary>
    Task<ChatLinkPreview?> RequestLinkPreview(int sessionId, string url);
    Task<IReadOnlyList<ChatReadState>> RequestChatReadStates();
    Task<ChatReadState> MarkChatRead(int sessionId,
        int messageId);
    Task<IReadOnlyList<ChatMessageReader>> RequestChatMessageReaders(int sessionId, int messageId);
    Task LeaveSession(int sessionId);
    Task KickFromHybridSession(int sessionId, int userId);
    Task MoveHybridSessionPeer(int sessionId, int userId, int targetSessionId);
    Task ApproveInHybridSession(int sessionId, int userId);
    Task RejectInHybridSession(int sessionId, int userId);
    Task ChangeChatSessionSettings(int sessionId, string name, string? description);

    Task ChangeHybridSessionSettings(int sessionId, string name, int capacity,
        bool isApprovalRequired, MediaSettings media);
    Task ChangeSessionPermissions(int sessionId,
        IReadOnlyList<PermissionOverride> overrides);

    /// <summary>
    /// Puts a file on the server over HTTP, in parts, and continues after a break in the connection.
    /// Failures come back as a result, never as an exception.
    /// </summary>
    /// <param name="progress">Reports how many bytes the server holds.</param>
    Task<MediaUploadOutcome> UploadMedia(MediaUpload upload, IProgress<long>? progress,
        CancellationToken cancellationToken);

    /// <summary>
    /// Writes an image of a message, or its reduced copy, into <paramref name="destination"/>.
    /// Failures come back as a result, never as an exception.
    /// </summary>
    /// <param name="progress">Reports how many bytes were received.</param>
    Task<MediaTransferResult> DownloadChatImage(int imageId, bool preview, Stream destination,
        IProgress<long>? progress, CancellationToken cancellationToken);

    /// <summary>
    /// Writes a file of a message into <paramref name="destination"/>.
    /// Failures come back as a result, never as an exception.
    /// </summary>
    /// <param name="progress">Reports how many bytes were received.</param>
    Task<MediaTransferResult> DownloadChatFile(int fileId, Stream destination, IProgress<long>? progress,
        CancellationToken cancellationToken);

    /// <summary>
    /// Writes <paramref name="length"/> bytes of a file of a message from <paramref name="offset"/> on into
    /// <paramref name="destination"/>, or fewer when the file ends first. Failures come back as a result, never as
    /// an exception.
    /// </summary>
    Task<MediaTransferResult> DownloadChatFileRange(int fileId, long offset, long length, Stream destination,
        CancellationToken cancellationToken);

    /// <summary>
    /// Writes the avatar with the id from <see cref="Client.Core.Users.AvatarAddress.IdOf"/> into
    /// <paramref name="destination"/>. Failures come back as a result, never as an exception.
    /// </summary>
    Task<MediaTransferResult> DownloadAvatar(string avatarId, Stream destination, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the image kept with a report into <paramref name="destination"/>. Failures come back as a result, never
    /// as an exception.
    /// </summary>
    Task<MediaTransferResult> DownloadReportPreview(string previewId, Stream destination, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the image of a link preview into <paramref name="destination"/>. Failures come back as a
    /// result, never as an exception.
    /// </summary>
    Task<MediaTransferResult> DownloadLinkPreviewImage(int previewId, Stream destination, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the frame a video of a message is shown with, when <see cref="Client.Core.Chat.ChatFileVideo.HasPreview"/>
    /// says it has one. Failures come back as the result, never as an exception.
    /// </summary>
    Task<MediaTransferResult> DownloadChatFilePreview(int fileId, Stream destination, CancellationToken cancellationToken);
}
