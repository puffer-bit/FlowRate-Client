using System.Collections.Concurrent;
using Shared.Models.Media;
using Shared.Permissions;
using Shared.Enums;
using Shared.Validation;
using Client.Core.Chat;
using Client.Core.Coordinator;
using Client.Core.Push;
using Client.Core.Sessions;
using Client.Core.Sessions.Hybrid;
using Client.Application.Ports;

namespace Client.Application.Coordinator;

public sealed partial class CoordinatorSession
{
    public event Action<RequestFailedException>? RequestRejected;

    public Task<RequestResult<(IDictionary<int, SessionModel> Sessions, SessionLayout Layout)>> GetAllSessions() =>
        SendAsync(_gateway.GetAllSessions);

    public Task<RequestResult<SessionModel>> GetSessionInfo(int sessionId) =>
        SendAsync(() => _gateway.GetSessionInfo(sessionId));

    public Task<RequestResult<SessionModel>> CreateConversation(NewSessionModel session) =>
        ValidateSession(session) && session.Options is NewChatSessionOptions { Kind: not ChatKind.ServerChannel }
            ? SendAsync(() => _gateway.CreateConversation(session))
            : Task.FromResult<RequestResult<SessionModel>>(ErrorCode.InvalidValue);

    public Task<RequestResult> CreateSession(NewSessionModel session) =>
        ValidateSession(session)
            ? SendAsync(() => _gateway.CreateSession(session))
            : Task.FromResult<RequestResult>(ErrorCode.InvalidValue);

    public bool ValidateSession(NewSessionModel newSession)
    {
        // Mirrors the server's checks on CreateSessionModel, so the user gets an answer without a round trip
        var name = newSession.Name;
        return !string.IsNullOrWhiteSpace(name)
               && name.Length <= Limits.SessionNameMaxLength
               && !name.Any(char.IsControl)
               && newSession.Options is not NewHybridSessionOptions { Capacity: < Limits.SessionCapacityMin or > Limits.SessionCapacityMax };
    }

    public Task<RequestResult> ChangeGroup(int sessionId, string name, int[] memberIds, int ownerId) =>
        SendAsync(() => _gateway.ChangeGroup(sessionId, name, memberIds, ownerId));

    public Task<RequestResult> LeaveGroup(int sessionId) =>
        SendAsync(() => _gateway.LeaveGroup(sessionId));

    public Task<RequestResult> DeleteSession(int sessionId) =>
        SendAsync(() => _gateway.DeleteSession(sessionId));

    public Task<RequestResult<int>> CreateSessionCategory(string name) =>
        ValidateCategoryName(name)
            ? SendAsync(() => _gateway.CreateSessionCategory(name))
            : Task.FromResult<RequestResult<int>>(ErrorCode.InvalidValue);

    public Task<RequestResult> RenameSessionCategory(int categoryId, string name) =>
        ValidateCategoryName(name)
            ? SendAsync(() => _gateway.RenameSessionCategory(categoryId, name))
            : Task.FromResult<RequestResult>(ErrorCode.InvalidValue);

    /// <summary>
    /// Mirrors the server's checks on a category name, so a bad one is not sent at all.
    /// </summary>
    public static bool ValidateCategoryName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && name.Length <= Limits.SessionCategoryNameMaxLength
        && !name.Any(char.IsControl);

    public Task<RequestResult> DeleteSessionCategory(int categoryId) =>
        SendAsync(() => _gateway.DeleteSessionCategory(categoryId));

    public Task<RequestResult> MoveSession(int sessionId, int? categoryId, int index) =>
        SendAsync(() => _gateway.MoveSession(sessionId, categoryId, index));

    public Task<RequestResult> MoveSessionCategory(int categoryId, int index) =>
        SendAsync(() => _gateway.MoveSessionCategory(categoryId, index));

    public Task<RequestResult> LeaveSession(int sessionId)
    {
        if (_voiceSessionId == sessionId)
            _voiceSessionId = NoVoiceSession;

        if (ConnectionStatus is not (CoordinatorState.Reconnecting or CoordinatorState.Suspended
                or CoordinatorState.Connecting))
            return SendAsync(() => _gateway.LeaveSession(sessionId));

        _postponedLeaves[sessionId] = true;

        // Back in between: nobody else would tell the server any more
        if (ConnectionStatus == CoordinatorState.Connected)
            SendPostponedLeaves();

        return Task.FromResult(RequestResult.Success);
    }

    // The sessions left while there was no connection: the server may still keep our place there
    private readonly ConcurrentDictionary<int, bool> _postponedLeaves = new();

    private void SendPostponedLeaves()
    {
        foreach (var sessionId in _postponedLeaves.Keys)
        {
            if (_postponedLeaves.TryRemove(sessionId, out _))
                _ = SendPostponedLeaveAsync(sessionId);
        }
    }

    private async Task SendPostponedLeaveAsync(int sessionId)
    {
        try
        {
            await _gateway.LeaveSession(sessionId);
        }
        catch (Exception exception) when (exception is RequestFailedException or TimeoutException)
        {
            // The server has taken us out by itself, or will once the place is kept no longer
        }
    }

    public Task<RequestResult> KickFromHybridSession(int sessionId, int userId) =>
        userId == _currentUser?.Id
            ? Task.FromResult<RequestResult>(ErrorCode.CannotTargetSelf)
            : SendAsync(() => _gateway.KickFromHybridSession(sessionId, userId));

    public Task<RequestResult> MoveHybridSessionPeer(int sessionId, int userId, int targetSessionId) =>
        userId == _currentUser?.Id
            ? Task.FromResult<RequestResult>(ErrorCode.CannotTargetSelf)
            : SendAsync(() => _gateway.MoveHybridSessionPeer(sessionId, userId, targetSessionId));

    public Task<RequestResult> ApproveInHybridSession(int sessionId, int userId) =>
        SendAsync(() => _gateway.ApproveInHybridSession(sessionId, userId));

    public Task<RequestResult> RejectInHybridSession(int sessionId, int userId) =>
        SendAsync(() => _gateway.RejectInHybridSession(sessionId, userId));

    public Task<RequestResult> ChangeChatSessionSettings(int sessionId, string name, string? description) =>
        SendAsync(() => _gateway.ChangeChatSessionSettings(sessionId, name.Trim(),
            string.IsNullOrWhiteSpace(description) ? null : description.Trim()));

    public Task<RequestResult> ChangeHybridSessionSettings(int sessionId, string name, int capacity,
        bool isApprovalRequired, MediaSettings media) =>
        SendAsync(() => _gateway.ChangeHybridSessionSettings(sessionId, name.Trim(), capacity, isApprovalRequired, media));

    public Task<RequestResult> ChangeSessionPermissions(int sessionId,
        IReadOnlyList<PermissionOverride> overrides) =>
        SendAsync(() => _gateway.ChangeSessionPermissions(sessionId, overrides));

    public async Task<RequestResult<TransportParameters?>> JoinHybridSession(int sessionId, string clientEpoch,
        bool isCameraOnDemand, IReadOnlyList<Shared.Enums.WebRTC.WebRTCVideoCodecs>? decodedCodecs,
        Shared.Models.Media.InboundStreamSettings receiveSettings, bool isResumable = false)
    {
        _postponedLeaves.TryRemove(sessionId, out _);
        var result = await SendAsync(() => _gateway.JoinHybridSession(sessionId, clientEpoch, isCameraOnDemand,
            decodedCodecs, receiveSettings, isResumable));
        if (result.IsSuccess)
            _voiceSessionId = sessionId;

        return result;
    }

    public async Task<RequestResult> ResumeHybridSession(int sessionId, string clientEpoch,
        Action<HybridSessionSnapshot> received)
    {
        try
        {
            await _gateway.ResumeHybridSession(sessionId, clientEpoch, received);
            _voiceSessionId = sessionId;
            return RequestResult.Success;
        }
        catch (RequestFailedException exception)
        {
            // Not told to the user: the session is joined again instead
            return new RequestResult(exception.Code, exception.Fields);
        }
        catch (TimeoutException)
        {
            return ErrorCode.TimedOut;
        }
    }

    public Task<RequestResult> ConnectHybridSessionTransport(int sessionId,
        DtlsParameters dtlsParameters) =>
        SendAsync(() => _gateway.ConnectHybridSessionTransport(sessionId, dtlsParameters));

    public Task<RequestResult<Dictionary<int, PeerModel>>> GetAllHybridSessionPeers(int sessionId,
        Action<IReadOnlyDictionary<int, PeerModel>>? received = null) =>
        SendAsync(() => _gateway.GetAllHybridSessionPeers(sessionId, received));

    public Task<RequestResult<OutboundTrack>> StartVideoShareInHybridSession(int sessionId, OutboundOffer offer) =>
        SendAsync(() => _gateway.StartVideoShareInHybridSession(sessionId, offer));

    public Task<RequestResult> StopVideoShareInHybridSession(int sessionId) =>
        SendAsync(() => _gateway.StopVideoShareInHybridSession(sessionId));

    public Task<RequestResult<OutboundTrack>> StartVoiceShareInHybridSession(int sessionId, OutboundOffer offer) =>
        SendAsync(() => _gateway.StartVoiceShareInHybridSession(sessionId, offer));

    public Task<RequestResult> StopVoiceShareInHybridSession(int sessionId) =>
        SendAsync(() => _gateway.StopVoiceShareInHybridSession(sessionId));

    public Task<RequestResult<ScreenShareOutbounds>> StartScreenShareInHybridSession(
        int sessionId, OutboundOffer offer, OutboundOffer? audioOffer) =>
        SendAsync(() => _gateway.StartScreenShareInHybridSession(sessionId, offer, audioOffer));

    public Task<RequestResult> StopScreenShareInHybridSession(int sessionId, bool isRestarting = false) =>
        SendAsync(() => _gateway.StopScreenShareInHybridSession(sessionId, isRestarting));

    public Task<RequestResult<ScreenShareInbounds?>> SetVideoWatchInHybridSession(
        int sessionId, int userId, MediaSourceType source, bool isWatching) =>
        SendAsync(() => _gateway.SetVideoWatchInHybridSession(sessionId, userId, source, isWatching));

    public Task<RequestResult> ResumeInboundsInHybridSession(int sessionId,
        IReadOnlyList<string> inboundIds) =>
        SendAsync(() => _gateway.ResumeInboundsInHybridSession(sessionId, inboundIds));

    public Task<RequestResult> SetMicrophoneMuteInHybridSession(int sessionId, bool isMuted) =>
        SendAsync(() => _gateway.SetMicrophoneMuteInHybridSession(sessionId, isMuted));

    public Task<RequestResult> SetSoundMuteInHybridSession(int sessionId, bool isMuted) =>
        SendAsync(() => _gateway.SetSoundMuteInHybridSession(sessionId, isMuted));

    public Task<RequestResult> SetAfkInHybridSession(int sessionId, bool isAfk, string? reason) =>
        SendAsync(() => _gateway.SetAfkInHybridSession(sessionId, isAfk, reason));

    public Task<RequestResult> SetMediaSubscriptionInHybridSession(int sessionId, bool voices, bool cameras) =>
        SendAsync(() => _gateway.SetMediaSubscriptionInHybridSession(sessionId, voices, cameras));

    public Task<RequestResult> PokeInHybridSession(int sessionId, int userId, string? message) =>
        SendAsync(() => _gateway.PokeInHybridSession(sessionId, userId, message));

    public async Task<RequestResult<ChatHistoryPage>> RequestChatHistoryPage(
        int sessionId, int? beforeMessageId, int take)
    {
        var result = await SendAsync(() => _gateway.RequestChatHistoryPage(sessionId, beforeMessageId, take));

        MarkMine(result.Value?.Messages);
        return result;
    }

    public async Task<RequestResult<ChatHistoryPage>> RequestChatPinnedMessages(int chatId)
    {
        var result = await SendAsync(() => _gateway.RequestChatPinnedMessages(chatId));
        MarkMine(result.Value?.Messages);
        return result;
    }

    public async Task<RequestResult<ChatHistoryWindow>> RequestChatHistoryWindow(int chatId, int messageId,
        Shared.Models.Requests.SessionActions.ChatSession.ChatHistoryDirection direction, int take)
    {
        var result = await SendAsync(() => _gateway.RequestChatHistoryWindow(chatId, messageId, direction, take));
        MarkMine(result.Value?.Messages);
        return result;
    }

    public Task<RequestResult> SetMessagePinned(int chatId, int messageId, bool pinned) =>
        SendAsync(() => _gateway.SetMessagePinned(chatId, messageId, pinned));

    public async Task<RequestResult<ChatChanges>> RequestChatChanges(
        int sessionId, long afterRevision, int take)
    {
        var result = await SendAsync(() => _gateway.RequestChatChanges(sessionId, afterRevision, take));

        MarkMine(result.Value?.Messages);
        return result;
    }

    private void MarkMine(IReadOnlyList<ChatMessageModel>? messages)
    {
        if (messages == null)
            return;

        var currentUserId = GetCurrentUser().Id;

        foreach (var message in messages)
            message.IsMine = message.SenderUserId == currentUserId;
    }

    public async Task<RequestResult<ChatMessageModel>> RequestChatMessage(int sessionId,
        int messageId)
    {
        var result = await SendAsync(() => _gateway.RequestChatMessage(sessionId, messageId));

        if (result.IsSuccess)
            result.Value.IsMine = result.Value.SenderUserId == GetCurrentUser().Id;

        return result;
    }

    public async Task<RequestResult> SetChatTyping(int sessionId, bool isTyping)
    {
        // Transient activity must not interrupt typing with a rejection dialog.
        try
        {
            await _gateway.SetChatTyping(sessionId, isTyping);
            return RequestResult.Success;
        }
        catch (RequestFailedException exception)
        {
            return new RequestResult(exception.Code, exception.Fields);
        }
        catch (TimeoutException)
        {
            return ErrorCode.TimedOut;
        }
    }

    public async Task<RequestResult<ChatMessageModel?>> SendChatMessage(NewChatMessage message)
    {
        var result = await SendAsync(() => _gateway.SendChatMessage(message.ChatId, message));

        if (result is { IsSuccess: true, Value: { } stored })
            stored.IsMine = stored.SenderUserId == GetCurrentUser().Id;

        return result;
    }

    public Task<RequestResult> DeleteChatMessage(int sessionId, int messageId) =>
        SendAsync(() => _gateway.DeleteChatMessage(sessionId, messageId));

    public Task<RequestResult> SetMessageReaction(int chatId, int messageId, string emoji, bool isAdded) =>
        SendAsync(() => _gateway.SetMessageReaction(chatId, messageId, emoji, isAdded));

    public Task<RequestResult> EditChatMessage(int sessionId, int messageId, ChatTextContent text,
        bool? isLinkPreviewDisabled = null) =>
        SendAsync(() => _gateway.EditChatMessage(sessionId, messageId, text.Text, isLinkPreviewDisabled));

    public Task<RequestResult<ChatLinkPreview?>> RequestLinkPreview(int chatId, string url) =>
        SendAsync(() => _gateway.RequestLinkPreview(chatId, url));

    public Task<RequestResult<IReadOnlyList<ChatReadState>>> RequestChatReadStates() =>
        SendAsync(_gateway.RequestChatReadStates);

    public Task<RequestResult<ChatReadState>> MarkChatRead(int chatId, int messageId) =>
        SendAsync(() => _gateway.MarkChatRead(chatId, messageId));

    public Task<RequestResult<IReadOnlyList<ChatMessageReader>>> RequestChatMessageReaders(int chatId, int messageId) =>
        SendAsync(() => _gateway.RequestChatMessageReaders(chatId, messageId));

    public Task<MediaUploadOutcome> UploadMedia(MediaUpload upload, IProgress<long>? progress = null,
        CancellationToken cancellationToken = default) =>
        _gateway.UploadMedia(upload, progress, cancellationToken);

    public Task<MediaTransferResult> DownloadAvatar(string avatarId, Stream destination,
        CancellationToken cancellationToken = default) =>
        _gateway.DownloadAvatar(avatarId, destination, cancellationToken);

    public Task<MediaTransferResult> DownloadChatFilePreview(int fileId, Stream destination,
        CancellationToken cancellationToken = default) =>
        _gateway.DownloadChatFilePreview(fileId, destination, cancellationToken);

    public Task<MediaTransferResult> DownloadLinkPreviewImage(int previewId, Stream destination,
        CancellationToken cancellationToken = default) =>
        _gateway.DownloadLinkPreviewImage(previewId, destination, cancellationToken);

    public Task<MediaTransferResult> DownloadChatImage(int imageId, bool preview, Stream destination,
        IProgress<long>? progress = null, CancellationToken cancellationToken = default) =>
        _gateway.DownloadChatImage(imageId, preview, destination, progress, cancellationToken);

    public Task<MediaTransferResult> DownloadChatFile(int fileId, Stream destination,
        IProgress<long>? progress = null, CancellationToken cancellationToken = default) =>
        _gateway.DownloadChatFile(fileId, destination, progress, cancellationToken);

    public Task<MediaTransferResult> DownloadChatFileRange(int fileId, long offset, long length, Stream destination,
        CancellationToken cancellationToken = default) =>
        _gateway.DownloadChatFileRange(fileId, offset, length, destination, cancellationToken);

    public Task<RequestResult<string?>> RegisterPushToken(string token, PushPlatform platform,
        PushKey key) =>
        SendAsync(() => _gateway.RegisterPushToken(token, platform, key));

    public Task<RequestResult> UnregisterPushToken(string token) =>
        SendAsync(() => _gateway.UnregisterPushToken(token));

    public Task<RequestResult<CoordinatorSettingsSnapshot>> GetCoordinatorSettings() =>
        SendAsync(_gateway.GetCoordinatorSettings);

    public Task<RequestResult<CoordinatorSettingsModel>> UpdateCoordinatorSettings(CoordinatorSettingsUpdate update,
        long expectedRevision) =>
        SendAsync(() => _gateway.UpdateCoordinatorSettings(update, expectedRevision));

    /// <summary>
    /// Turns the ways a request fails into its result. The failures of the request as a whole that the user
    /// is told about (too many requests, missing permissions...) are reported through <see cref="RequestRejected"/>
    /// as well; a timeout or a lost connection is just a result.
    /// </summary>
    private async Task<RequestResult> SendAsync(Func<Task> request)
    {
        try
        {
            await request();
            return RequestResult.Success;
        }
        catch (RequestFailedException exception)
        {
            return OnRequestFailed(exception);
        }
        catch (TimeoutException)
        {
            return ErrorCode.TimedOut;
        }
    }

    /// <summary>
    /// The same for requests that return a value.
    /// </summary>
    private async Task<RequestResult<T>> SendAsync<T>(Func<Task<T>> request)
    {
        try
        {
            return await request();
        }
        catch (RequestFailedException exception)
        {
            return OnRequestFailed(exception);
        }
        catch (TimeoutException)
        {
            return ErrorCode.TimedOut;
        }
    }

    private RequestResult OnRequestFailed(RequestFailedException exception)
    {
        var result = new RequestResult(exception.Code, exception.Fields);

        if (result.IsRejected)
        {
            LogRequestRejected(LogName, exception.Message);
            RequestRejected?.Invoke(exception);
        }

        return result;
    }
}
