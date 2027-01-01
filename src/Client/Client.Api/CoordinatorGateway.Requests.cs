using System.Diagnostics.CodeAnalysis;
using Shared.Models.DataTransferObjects;
using Shared.Permissions;
using Client.Api.Mappers;
using Shared.Enums;
using Shared.Enums.Auth;
using Shared.Enums.User;
using Shared.Models;
using Shared.Models.Requests;
using Shared.Models.Requests.Auth;
using Shared.Models.Requests.Coordinator;
using Shared.Models.Requests.Heartbeat;
using Shared.Models.Requests.SessionActions.ChatSession;
using Shared.Models.Requests.SessionActions.Generic;
using Shared.Models.Requests.SessionActions.HybridSession;
using Shared.Models.Responses;
using Shared.Models.Responses.Auth;
using Shared.Models.Responses.Coordinator;
using Shared.Models.Responses.Heartbeat;
using Shared.Models.Responses.SessionActions.ChatSession;
using Shared.Models.Responses.SessionActions.Generic;
using Shared.Models.Responses.SessionActions.HybridSession;
using Shared.Validation;
using Client.Core.Chat;
using Client.Core.Moderation;
using Client.Core.Coordinator;
using Client.Core.Push;
using Client.Core.Sessions;
using Client.Core.Sessions.Hybrid;
using Client.Core.Users;
using Client.Application.Ports;

namespace Client.Api;

internal sealed partial class CoordinatorGateway
{
    public async Task<(string Nonce, string CoordinatorId)> GetLoginChallengeAsync()
    {
        var response = await SendRequestAsync<LoginChallengeResponse>(new LoginChallengeRequest());
        return (response.Nonce, response.CoordinatorId);
    }

    public async Task<AuthenticationResult> LoginAsync(string? serverPassword, LoginMethodDTO method) =>
        ToResult(await SendRequestAsync<LoginResponse>(new LoginRequest(serverPassword, method, Device())));

    public async Task<Client.Application.Coordinator.DeviceLinkCode> StartDeviceLinkAsync(string? serverPassword,
        NewDeviceDTO newDevice)
    {
        var response = await SendRequestAsync<DeviceLinkStartResponse>(
            new DeviceLinkStartRequest(serverPassword, newDevice, Device()));
        return new Client.Application.Coordinator.DeviceLinkCode(response.Code, response.ExpiresAt);
    }

    private static AuthenticationResult ToResult(LoginResponse response) => new(
        response.AuthResult,
        response.User?.ToModel(),
        response.DeviceId,
        response.AuthResult == AuthResult.SecondStageRequired
            ? AccountSecurityMapper.ToLoginChallenge(response.Factors, response.PasskeyOptions)
            : null);

    private DeviceInfoDTO Device() => new(
        Truncate(_client.DeviceName, Limits.DeviceNameMaxLength),
        _client.Platform,
        Truncate(_client.AppVersion, Limits.AppVersionMaxLength),
        Truncate(_client.OsVersion, Limits.OsVersionMaxLength),
        Truncate(_client.Architecture, Limits.ArchitectureMaxLength));

    [return: NotNullIfNotNull(nameof(value))]
    private static string? Truncate(string? value, int maxLength) =>
        value == null || value.Length <= maxLength ? value : value[..maxLength];

    public async Task<AuthenticationResult> FinishLoginAsync(string? password, string? twoFactorCode) =>
        ToResult(await SendRequestAsync<LoginResponse>(new LoginProofRequest(password, twoFactorCode)));

    public async Task<CoordinatorSessionModel?> GetCoordinatorInfo()
    {
        var request = new CoordinatorInfoRequest();
        var coordinatorInfoResponse = await SendRequestAsync<CoordinatorInfoResponse>(request);

        return coordinatorInfoResponse.Coordinator.ToModel();
    }

    public async Task<CoordinatorSettingsSnapshot> GetCoordinatorSettings()
    {
        var response = await SendRequestAsync<CoordinatorSettingsResponse>(new CoordinatorSettingsRequest());

        return new CoordinatorSettingsSnapshot(response.Settings.ToModel(),
            response.SFUNodes.Select(node => node.ToModel()).ToList(), response.DatabaseProvider);
    }

    public async Task<CoordinatorSettingsModel> UpdateCoordinatorSettings(CoordinatorSettingsUpdate update,
        long expectedRevision)
    {
        var request = new CoordinatorUpdateSettingsRequest(update.ToDto(), expectedRevision);
        var response = await SendRequestAsync<CoordinatorUpdateSettingsResponse>(request);

        return response.Settings.ToModel();
    }

    public async Task<IReadOnlyList<RoleModel>> GetRoles() =>
        (await SendRequestAsync<CoordinatorRolesResponse>(new CoordinatorRolesRequest())).Roles.ToModels();

    public async Task<RoleModel> CreateRole(RoleChange change) =>
        ToRole(await SendRequestAsync<CoordinatorRoleResponse>(new CoordinatorCreateRoleRequest(change.ToDto())));

    public async Task<RoleModel> UpdateRole(int roleId, RoleChange change, long expectedRevision)
    {
        var request = new CoordinatorUpdateRoleRequest(roleId, change.ToDto(), expectedRevision);

        return ToRole(await SendRequestAsync<CoordinatorRoleResponse>(request));
    }

    private static RoleModel ToRole(CoordinatorRoleResponse response) =>
        response.Role?.ToModel() ?? throw new UnexpectedResponseException("The role response carries no role");

    public Task DeleteRole(int roleId) =>
        SendRequestAsync<CoordinatorRoleResponse>(new CoordinatorDeleteRoleRequest(roleId));

    public async Task<IReadOnlyList<RoleModel>> ReorderRoles(IReadOnlyList<int> roleIds)
    {
        var response = await SendRequestAsync<CoordinatorRolesResponse>(
            new CoordinatorReorderRolesRequest(roleIds.ToList()));

        return response.Roles.ToModels();
    }

    public async Task<IReadOnlyList<int>> SetUserRole(int userId, int roleId, bool has)
    {
        Request request = has
            ? new CoordinatorAssignRoleRequest(userId, roleId)
            : new CoordinatorUnassignRoleRequest(userId, roleId);
        var response = await SendRequestAsync<CoordinatorUserRolesResponse>(request);

        return response.RoleIds.ToList();
    }

    public async Task<UserModel?> GetUserInfo(int userId)
    {
        var users = await GetUsersInfo([userId]);

        return users != null && users.TryGetValue(userId, out var user) ? user : null;
    }

    public async Task<Dictionary<int, UserModel>?> GetUsersInfo(List<int> userIds)
    {
        try
        {
            var response = await SendRequestAsync<CoordinatorUserInfoResponse>(new CoordinatorUserInfoRequest(userIds));

            return response.Users.ToDictionary(pair => pair.Key, pair => pair.Value.ToModel());
        }
        catch (RequestFailedException)
        {
            return null;
        }
    }

    public async Task<List<UserModel>> SearchUsers(string query, int limit)
    {
        try
        {
            var response = await SendRequestAsync<CoordinatorUserSearchResponse>(
                new CoordinatorUserSearchRequest(query, limit));

            return response.Users.Select(user => user.ToModel()).ToList();
        }
        catch (RequestFailedException)
        {
            return [];
        }
    }

    public async Task<IReadOnlyList<UserRelation>> GetUserRelations() =>
        (await SendRequestAsync<CoordinatorUserRelationsResponse>(new CoordinatorUserRelationsRequest()))
        .Relations.Select(relation => relation.ToModel()).ToList();

    public async Task<UserRelation> SetContact(int userId, bool isContact) =>
        (await SendRequestAsync<CoordinatorUserRelationResponse>(new CoordinatorSetContactRequest(userId, isContact)))
        .Relation.ToModel();

    public async Task<UserRelation> SetBlocked(int userId, bool isBlocked) =>
        (await SendRequestAsync<CoordinatorUserRelationResponse>(new CoordinatorSetBlockedRequest(userId, isBlocked)))
        .Relation.ToModel();

    public Task ReportMessage(int chatId, int messageId, ReportReason reason, string? comment) =>
        SendRequestAsync<CoordinatorReportSentResponse>(
            new CoordinatorReportMessageRequest(chatId, messageId, reason, comment));

    public Task ReportUser(int userId, ReportReason reason, string? comment) =>
        SendRequestAsync<CoordinatorReportSentResponse>(new CoordinatorReportUserRequest(userId, reason, comment));

    public async Task<IReadOnlyList<Report>> GetReports() =>
        (await SendRequestAsync<CoordinatorReportsResponse>(new CoordinatorReportsRequest()))
        .Reports.Select(report => report.ToModel()).ToList();

    public async Task<Report> SetReportClosed(int reportId, bool isClosed) =>
        (await SendRequestAsync<CoordinatorReportResponse>(new CoordinatorSetReportClosedRequest(reportId, isClosed)))
        .Report.ToModel();

    public async Task<Report> DeleteReportedMessage(int reportId) =>
        (await SendRequestAsync<CoordinatorReportResponse>(new CoordinatorDeleteReportedMessageRequest(reportId)))
        .Report.ToModel();

    public async Task<IReadOnlyList<UserModel>> SetChatViewersSubscription(int chatId,
        Guid subscriptionId, bool subscribe)
    {
        var response = await SendRequestAsync<ChatViewersResponse>(
            new ChatViewersRequest(chatId, subscriptionId, subscribe));
        return response.Users.Select(user => user.ToModel()).ToList();
    }

    public async Task<IReadOnlyList<UserModel>> GetAllUsers()
    {
        var response = await SendRequestAsync<CoordinatorUserListResponse>(new CoordinatorUserListRequest());

        return response.Users.Select(user => user.ToModel()).ToList();
    }

    public async Task<IReadOnlyList<Shared.Models.DataTransferObjects.BanDTO>> GetBans() =>
        (await SendRequestAsync<CoordinatorBansResponse>(new CoordinatorBansRequest())).Bans;

    public async Task RevokeBan(Guid banId) =>
        await SendRequestAsync<CoordinatorRevokeBanResponse>(new CoordinatorRevokeBanRequest(banId));

    public async Task<UserModel> SetUserFrozen(int userId, bool isFrozen, DateTimeOffset? until = null) =>
        (await SendRequestAsync<CoordinatorFreezeResponse>(new CoordinatorFreezeRequest(userId, isFrozen, until))).User.ToModel();

    public async Task<UserModel> BanUser(int userId, BanKind kind, string? reason = null, DateTimeOffset? expiresAt = null,
        string? address = null) =>
        (await SendRequestAsync<CoordinatorBanResponse>(
            new CoordinatorBanRequest(userId, kind, reason, expiresAt, address))).User.ToModel();

    public Task DeleteUser(int userId) =>
        SendRequestAsync<CoordinatorDeleteUserResponse>(new CoordinatorDeleteUserRequest(userId));

    public async Task<IReadOnlyList<UserModel>> GetBots() =>
        (await SendRequestAsync<CoordinatorBotsResponse>(new CoordinatorBotsRequest())).Bots
        .Select(bot => bot.ToModel()).ToList();

    public async Task<(UserModel Bot, BotLoginCodeDTO LoginCode)> CreateBot(string username, bool isDebug)
    {
        var response =
            await SendRequestAsync<CoordinatorCreateBotResponse>(new CoordinatorCreateBotRequest(username, isDebug));
        return (response.Bot.ToModel(), response.LoginCode);
    }

    public async Task<BotLoginCodeDTO> NewBotLoginCode(int botId, bool endDevices) =>
        (await SendRequestAsync<CoordinatorBotLoginCodeResponse>(new CoordinatorBotLoginCodeRequest(botId, endDevices)))
        .LoginCode;

    public Task DeleteBot(int botId) =>
        SendRequestAsync<CoordinatorDeleteBotResponse>(new CoordinatorDeleteBotRequest(botId));

    public async Task<UserModel> ChangeUsername(string username, int? userId = null)
    {
        var request = new CoordinatorChangeUsernameRequest(username, userId);

        return (await SendRequestAsync<CoordinatorChangeUsernameResponse>(request)).User.ToModel();
    }

    public async Task<UserModel> SetAvatar(string? uploadId, int? userId = null)
    {
        var request = new CoordinatorSetAvatarRequest(uploadId, userId);

        return (await SendRequestAsync<CoordinatorSetAvatarResponse>(request)).User.ToModel();
    }

    public Task SetIdleLevel(IdleLevel level) =>
        SendRequestAsync<CoordinatorSetIdleResponse>(new CoordinatorSetIdleRequest(level));

    public async Task<UserModel> SetStatus(UserStatus status)
    {
        var request = new CoordinatorSetUserStatusRequest(status);

        return (await SendRequestAsync<CoordinatorSetUserStatusResponse>(request)).User.ToModel();
    }

    public async Task<string?> RegisterPushToken(string token, PushPlatform platform, PushKey key)
    {
        var request = new RegisterPushTokenRequest(token, platform, key.KeyId, Convert.ToBase64String(key.Key));

        return (await SendRequestAsync<RegisterPushTokenResponse>(request)).ReplyToken;
    }

    public Task UnregisterPushToken(string token) =>
        SendRequestAsync<UnregisterPushTokenResponse>(new UnregisterPushTokenRequest(token));

    public async Task<SessionModel> GetSessionInfo(int sessionId)
    {
        var response = await SendRequestAsync<SessionInfoResponse>(new SessionInfoRequest(sessionId));

        return response.Sessions.TryGetValue(sessionId, out var session)
            ? session.ToModel()
            : throw new UnexpectedResponseException($"The info of session {sessionId} does not carry it");
    }

    public async Task<(IDictionary<int, SessionModel> Sessions, SessionLayout Layout)> GetAllSessions()
    {
        var response = await SendRequestAsync<SessionInfoResponse>(new SessionInfoRequest(null));

        return (response.Sessions.ToDictionary(pair => pair.Key, pair => pair.Value.ToModel()),
            response.Layout?.ToModel() ?? throw new UnexpectedResponseException("The session list carries no layout"));
    }

    public async Task<SessionModel> CreateConversation(NewSessionModel session)
    {
        var response = await SendRequestAsync<CreateSessionResponse>(new CreateSessionRequest(session.ToDto()));
        return response.Session.ToModel();
    }

    public Task CreateSession(NewSessionModel newSession) =>
        SendRequestAsync<CreateSessionResponse>(new CreateSessionRequest(newSession.ToDto()));

    public Task ChangeGroup(int sessionId, string name, int[] memberIds, int ownerId) =>
        SendRequestAsync<ChangeGroupResponse>(new ChangeGroupRequest(sessionId, name, memberIds, ownerId));

    public Task LeaveGroup(int sessionId) =>
        SendRequestAsync<LeaveGroupResponse>(new LeaveGroupRequest(sessionId));

    public Task SetGroupAvatar(int sessionId, string? uploadId) =>
        SendRequestAsync<SetGroupAvatarResponse>(new SetGroupAvatarRequest(sessionId, uploadId));

    public Task DeleteSession(int sessionId) =>
        SendRequestAsync<DeleteSessionResponse>(new DeleteSessionRequest(sessionId));

    public async Task<int> CreateSessionCategory(string name)
    {
        var response = await SendRequestAsync<SessionLayoutResponse>(new CreateSessionCategoryRequest(name));

        return response.CategoryId ?? throw new UnexpectedResponseException("The new category has no id");
    }

    public Task RenameSessionCategory(int categoryId, string name) =>
        SendRequestAsync<SessionLayoutResponse>(new RenameSessionCategoryRequest(categoryId, name));

    public Task DeleteSessionCategory(int categoryId) =>
        SendRequestAsync<SessionLayoutResponse>(new DeleteSessionCategoryRequest(categoryId));

    public Task MoveSession(int sessionId, int? categoryId, int index) =>
        SendRequestAsync<SessionLayoutResponse>(new MoveSessionRequest(sessionId, categoryId, index));

    public Task MoveSessionCategory(int categoryId, int index) =>
        SendRequestAsync<SessionLayoutResponse>(new MoveSessionCategoryRequest(categoryId, index));

    public async Task<ChatHistoryPage> RequestChatHistoryPage(int sessionId, int? beforeMessageId, int take)
    {
        var request = new ChatSessionHistoryPageRequest(sessionId, beforeMessageId, take);
        var response = await SendRequestAsync<ChatSessionHistoryPageResponse>(request);

        return new ChatHistoryPage(response.Messages.Select(message => message.ToModel()).ToList(),
            response.CurrentRevision);
    }

    public async Task<ChatHistoryPage> RequestChatPinnedMessages(int chatId)
    {
        var response = await SendRequestAsync<ChatPinnedMessagesResponse>(new ChatPinnedMessagesRequest(chatId));
        return new ChatHistoryPage(response.Messages.Select(message => message.ToModel()).ToList(), response.CurrentRevision);
    }

    public async Task<ChatHistoryWindow> RequestChatHistoryWindow(int chatId, int messageId,
        ChatHistoryDirection direction, int take)
    {
        var response = await SendRequestAsync<ChatHistoryWindowResponse>(new ChatHistoryWindowRequest(chatId, messageId, direction, take));
        return new ChatHistoryWindow(response.Messages.Select(message => message.ToModel()).ToList(),
            response.CurrentRevision, response.HasOlder, response.HasNewer);
    }

    public Task SetMessagePinned(int chatId, int messageId, bool pinned) =>
        SendRequestAsync<SetMessagePinnedResponse>(new SetMessagePinnedRequest(chatId, messageId, pinned));

    public async Task<ChatChanges> RequestChatChanges(int sessionId, long afterRevision, int take)
    {
        var request = new ChatSessionChangesRequest(sessionId, afterRevision, take);
        var response = await SendRequestAsync<ChatSessionChangesResponse>(request);

        return new ChatChanges(response.Messages.Select(message => message.ToModel()).ToList(),
            response.CurrentRevision, response.HasMore, response.Reset);
    }

    public async Task<IReadOnlyList<ChatReadState>> RequestChatReadStates()
    {
        var response = await SendRequestAsync<ChatReadStatesResponse>(new ChatReadStatesRequest());

        return response.States.Select(state => state.ToModel()).ToList();
    }

    public async Task<ChatReadState> MarkChatRead(int sessionId, int messageId)
    {
        var response = await SendRequestAsync<ChatMarkReadResponse>(new ChatMarkReadRequest(sessionId, messageId));

        return response.State.ToModel();
    }

    public async Task<IReadOnlyList<ChatMessageReader>> RequestChatMessageReaders(int sessionId, int messageId)
    {
        var response = await SendRequestAsync<ChatMessageReadersResponse>(
            new ChatMessageReadersRequest(sessionId, messageId));

        return response.Readers.Select(reader => new ChatMessageReader(reader.UserId,
            reader.ReadAt)).ToList();
    }

    public async Task<ChatMessageModel> RequestChatMessage(int sessionId, int messageId)
    {
        var request = new ChatSessionMessageRequest(sessionId, messageId);

        return (await SendRequestAsync<ChatSessionMessageResponse>(request)).Message.ToModel();
    }

    public Task SetChatTyping(int sessionId, bool isTyping) =>
        SendRequestAsync<ChatTypingResponse>(new ChatTypingRequest(sessionId, isTyping));

    public async Task<ChatMessageModel?> SendChatMessage(int sessionId, NewChatMessage newMessage) =>
        (await SendRequestAsync<SendMessageResponse>(new SendMessageRequest(sessionId, newMessage.ToDto()))).Message?.ToModel();

    public async Task<ChatMessageModel?> ForwardChatMessage(int chatId, int sourceChatId, int messageId,
        Guid clientMessageId) =>
        (await SendRequestAsync<ForwardMessageResponse>(new ForwardMessageRequest(chatId, sourceChatId, messageId)
        {
            ClientMessageId = clientMessageId
        })).Message?.ToModel();

    public Task DeleteChatMessage(int sessionId, int messageId) =>
        SendRequestAsync<DeleteMessageResponse>(new DeleteMessageRequest(sessionId, messageId));

    public Task SetMessageReaction(int sessionId, int messageId, string emoji, bool isAdded) =>
        SendRequestAsync<SetMessageReactionResponse>(new SetMessageReactionRequest(sessionId, messageId, emoji, isAdded));

    public Task EditChatMessage(int sessionId, int messageId, string text, bool? isLinkPreviewDisabled) =>
        SendRequestAsync<EditMessageResponse>(new EditMessageRequest(sessionId, messageId, text, isLinkPreviewDisabled));

    public async Task<ChatLinkPreview?> RequestLinkPreview(int sessionId, string url) =>
        (await SendRequestAsync<ChatLinkPreviewResponse>(new ChatLinkPreviewRequest(sessionId, url))).Preview?.ToModel();

    public Task LeaveSession(int sessionId) =>
        SendRequestAsync<LeaveSessionResponse>(new LeaveSessionRequest(sessionId));

    public Task KickFromHybridSession(int sessionId, int userId) =>
        SendRequestAsync<KickFromSessionResponse>(new KickFromSessionRequest(sessionId, userId, null));

    public Task MoveHybridSessionPeer(int sessionId, int userId, int targetSessionId) =>
        SendRequestAsync<HybridSessionMovePeerResponse>(
            new HybridSessionMovePeerRequest(sessionId, userId, targetSessionId));

    public Task ApproveInHybridSession(int sessionId, int userId) =>
        SendRequestAsync<ApproveUserResponse>(new ApproveUserRequest(sessionId, userId));

    public Task RejectInHybridSession(int sessionId, int userId) =>
        SendRequestAsync<RejectUserResponse>(new RejectUserRequest(sessionId, userId, null));

    public Task ChangeChatSessionSettings(int sessionId, string name, string? description) =>
        SendRequestAsync<ChangeChatSessionSettingsResponse>(new ChangeChatSessionSettingsRequest(sessionId, name, description));

    public Task ChangeHybridSessionSettings(int sessionId, string name, int capacity, bool isApprovalRequired,
        MediaSettings media) =>
        SendRequestAsync<ChangeHybridSessionSettingsResponse>(new ChangeHybridSessionSettingsRequest(sessionId, name,
            capacity, isApprovalRequired, media.ToDto()));

    public Task ChangeSessionPermissions(int sessionId, IReadOnlyList<PermissionOverride> overrides) =>
        SendRequestAsync<ChangeSessionPermissionsResponse>(
            new ChangeSessionPermissionsRequest(sessionId, overrides.ToDTO()));

    private Task SendPingAsync() =>
        SendRequestAsync<HeartbeatPingResponse>(new HeartbeatPingRequest());

    /// <exception cref="UnexpectedResponseException">The server answered with another response type.</exception>
    private async Task<TResponse> SendRequestAsync<TResponse>(Request request) where TResponse : Response
    {
        var response = await SendRequestAsync(request);

        return response as TResponse ?? throw new UnexpectedResponseException(
            $"{request.GetType().Name} was answered with {response.GetType().Name} instead of {typeof(TResponse).Name}");
    }

    private Task<BaseMessage> SendRequestAsync(Request request)
    {
        // The server rejects the same things; checking here saves the round trip and the strike
        if (!MessageValidator.TryValidate(request, out var errors))
        {
            var details = string.Join("; ", errors);
            LogInvalidRequestNotSent(request.GetType().Name, details);
            return Task.FromException<BaseMessage>(new RequestFailedException(ErrorCode.InvalidRequest, details));
        }

        return _responseAwaiter.SendAndWaitAsync(request.RequestId, () =>
        {
            // Fails at once instead of waiting out the response timeout on a dead connection
            if (!_webSocketGateway.SendMessage(request))
                throw new ConnectionLostException("Not connected to the coordinator");
        });
    }
}
