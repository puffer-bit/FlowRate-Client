using System.Reflection;
using Client.Application.Ports;
using Client.Application.Ports.Repositories;
using Client.Core.Chat;
using Client.Core.Coordinator;
using Client.Core.Moderation;
using Client.Core.Push;
using Client.Core.Sessions;
using Client.Core.Users;
using Shared.Enums;
using Shared.Enums.Auth;
using Shared.Enums.User;

namespace Client.Application.Tests.Fakes;

/// <summary>
/// A coordinator that accepts every login. Only what a connection needs is answered; any other
/// request of the wide gateway interface fails the test that makes it.
/// </summary>
public class FakeGateway : DispatchProxy
{
    public const string CoordinatorId = "coordinator";

    public Func<int, Guid, Shared.Models.DataTransferObjects.ChatCallAction,
        Task<Shared.Models.DataTransferObjects.ChatCallDTO>>? CallHandler { get; set; }
    public int Connects { get; private set; }
    public int Disconnects { get; private set; }
    public List<(string Token, PushPlatform Platform, PushKey Key)> Registered { get; } = [];
    public List<string> Unregistered { get; } = [];
    public List<NewSessionModel> CreatedSessions { get; } = [];
    /// <summary>What the server fails the push requests with; null accepts them.</summary>
    public ErrorCode? PushError { get; set; }
    public string ReplyToken { get; set; } = "reply-token";

    /// <summary>The uploads the server holds, by the id it gave them.</summary>
    public Dictionary<string, (MediaUpload Upload, byte[] Content)> Uploads { get; } = [];
    public MediaTransferResult UploadResult { get; set; } = MediaTransferResult.NoError;

    /// <summary>The avatar requests: the upload, null for a reset, and the user named.</summary>
    public List<(string? UploadId, int? UserId)> AvatarRequests { get; } = [];
    public ErrorCode? AvatarError { get; set; }
    public List<(int SessionId, string? UploadId)> GroupAvatarRequests { get; } = [];

    /// <summary>The roles the server answers the login with, lowest first.</summary>
    public IReadOnlyList<RoleModel> Roles { get; set; } =
    [
        new(1, "@everyone", null, 0, Permission.CreateSessions, true, 0),
        new(2, "Admin", null, 1, Permission.Administrator, false, 0)
    ];

    /// <summary>The features the server declares.</summary>
    public string[] Features { get; set; } = [];

    /// <summary>The contacts and the blocked users of the one who logs in, by the id of the user.</summary>
    public Dictionary<int, UserRelation> Relations { get; } = [];

    /// <summary>What the server refuses the requests about contacts and blocked users with.</summary>
    public ErrorCode? RelationsError { get; set; }

    /// <summary>The reports for those who manage them, by id.</summary>
    public Dictionary<int, Report> Reports { get; } = [];

    /// <summary>Holds back the list of reports until it is done.</summary>
    public Task ReportsReady { get; set; } = Task.CompletedTask;
    public int ReportRequests { get; private set; }

    private async Task<IReadOnlyList<Report>> GetReports()
    {
        ReportRequests++;
        var reports = Reports.Values.ToList();
        await ReportsReady;
        return reports;
    }

    private Task<UserRelation> SetRelation(int userId, Func<UserRelation, UserRelation> change)
    {
        if (RelationsError is { } error)
            return Fail<UserRelation>(error);
        var user = new UserModel { Id = userId, CoordinatorInstanceId = CoordinatorId, Username = $"user{userId}" };
        return Task.FromResult(Relations[userId] = change(Relations.GetValueOrDefault(userId, new UserRelation(user, false, false))));
    }

    /// <summary>What the server fails the login with; null lets it go on.</summary>
    public ErrorCode? LoginError { get; set; }

    /// <summary>What the server refuses the deletion of the account with.</summary>
    public Shared.Enums.ErrorCode? DeleteAccountError { get; set; }
    public string? LoginErrorDetails { get; set; }
    public string? TransportBanReason { get; set; }

    /// <summary>The users banned, frozen, reinstated or deleted, with the state asked; null for a deletion.</summary>
    public List<(int UserId, UserState? State)> ModerationRequests { get; } = [];
    public List<DateTimeOffset?> FreezeEnds { get; } = [];
    public List<Shared.Models.DataTransferObjects.BanDTO> Bans { get; } = [];
    public List<Guid> RevokedBans { get; } = [];

    /// <summary>What a login by username asks for; null lets the user in at once.</summary>
    public LoginChallenge? Challenge { get; set; }

    /// <summary>The account password the second login stage takes.</summary>
    public string? AccountPassword { get; set; }

    /// <summary>The one-time code the second login stage takes.</summary>
    public string? TwoFactorCode { get; set; }

    /// <summary>The answers to the second login stage, as they came.</summary>
    public List<(string? Password, string? Code)> SecondStageAnswers { get; } = [];

    /// <summary>The method of every login.</summary>
    public List<Shared.Models.DataTransferObjects.LoginMethodDTO> SentLogins { get; } = [];

    /// <summary>The devices the server knows, with their public keys.</summary>
    public Dictionary<Guid, byte[]> Devices { get; } = [];

    /// <summary>The nonce of the last challenge given out.</summary>
    public string Nonce { get; private set; } = "nonce";

    private int _challenges;

    /// <summary>
    /// The chats the server lists and every change of their messages, in the order of their revisions: a
    /// deleted message is a change with <see cref="ChatMessageModel.IsDeleted"/>.
    /// </summary>
    public Dictionary<int, List<ChatMessageModel>> ChatChanges { get; } = [];

    /// <summary>The revisions the changes of a chat were asked after.</summary>
    public List<(int ChatId, long AfterRevision)> ChangeRequests { get; } = [];

    private ChatHistoryPage HistoryPage(int chatId)
    {
        var changes = ChatChanges[chatId];
        var newest = changes.Where(message => !message.IsDeleted).GroupBy(message => message.Id)
            .Select(group => group.Last()).OrderByDescending(message => message.Id).Take(1).ToList();
        return new ChatHistoryPage(newest, changes.Count == 0 ? 0 : changes.Max(message => message.Revision));
    }

    private Client.Core.Chat.ChatChanges ChangesAfter(int chatId, long afterRevision)
    {
        ChangeRequests.Add((chatId, afterRevision));
        var changes = ChatChanges[chatId];
        return new Client.Core.Chat.ChatChanges(changes.Where(message => message.Revision > afterRevision).ToList(),
            changes.Count == 0 ? 0 : changes.Max(message => message.Revision), false, false);
    }

    /// <summary>The roles of the user who logs in.</summary>
    public IReadOnlyList<int> UserRoleIds { get; set; } = [];

    /// <summary>Hands the session an event as the server would send it.</summary>
    public void Raise(Client.Core.Coordinator.CoordinatorEvent coordinatorEvent) => _eventReceived?.Invoke(coordinatorEvent);

    /// <summary>Whether the socket is open, as the gateway under test would see it.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>False makes every connect fail, as an unreachable server does.</summary>
    public bool IsReachable { get; set; } = true;

    /// <summary>False leaves the checks of the connection without an answer.</summary>
    public bool IsAnswering { get; set; } = true;

    public int Checks { get; private set; }

    /// <summary>True leaves the logins without an answer.</summary>
    public bool IsLoginStuck { get; set; }

    /// <summary>How many of the disconnects dropped a connection that no longer answered.</summary>
    public int LostDisconnects { get; private set; }

    /// <summary>How long closing the socket takes, as a server slow to answer the close does.</summary>
    public TimeSpan DisconnectDuration { get; set; }

    /// <summary>
    /// How many times a connect or a disconnect started while another was still running: the real
    /// gateway holds one socket, and two of them at once close each other's.
    /// </summary>
    public int OverlappingCalls => Volatile.Read(ref _overlappingCalls);

    private Action<string>? _connectionLost;
    private Action<Client.Core.Coordinator.CoordinatorEvent>? _eventReceived;
    private int _runningCalls;
    private int _overlappingCalls;

    public static (ICoordinatorGateway Gateway, FakeGateway Fake) Create()
    {
        var gateway = Create<ICoordinatorGateway, FakeGateway>();
        return (gateway, (FakeGateway)(object)gateway);
    }

    public void LoseConnection()
    {
        IsOpen = false;
        _connectionLost?.Invoke("test");
    }

    private async Task<TransportConnectResult> ConnectAsync()
    {
        Enter();
        try
        {
            await Task.Yield();
            Connects++;
            IsOpen = IsReachable && TransportBanReason == null;
            return new TransportConnectResult(IsOpen, IsOpen ? null : "unreachable", BanReason: TransportBanReason);
        }
        finally
        {
            Interlocked.Decrement(ref _runningCalls);
        }
    }

    private async Task DisconnectAsync(bool isLost)
    {
        Enter();
        try
        {
            Disconnects++;
            if (isLost)
                LostDisconnects++;
            IsOpen = false;
            if (DisconnectDuration > TimeSpan.Zero)
                await Task.Delay(DisconnectDuration);
        }
        finally
        {
            Interlocked.Decrement(ref _runningCalls);
        }
    }

    private async Task<MediaUploadOutcome> UploadAsync(MediaUpload upload)
    {
        if (UploadResult != MediaTransferResult.NoError)
            return new MediaUploadOutcome(UploadResult, null);

        await using var content = await upload.OpenContent();
        using var received = new MemoryStream();
        await content.CopyToAsync(received);

        var id = $"{Uploads.Count + 1:x32}";
        Uploads[id] = (upload, received.ToArray());
        return new MediaUploadOutcome(MediaTransferResult.NoError, id);
    }

    public string ActiveCoordinatorId { get; set; } = CoordinatorId;

    private UserModel LoggedInUser() =>
        new() { Id = 1, CoordinatorInstanceId = ActiveCoordinatorId, Username = "alice", RoleIds = UserRoleIds };

    // The device being added by a login that waits for its second stage
    private byte[]? _pendingDevice;

    private AuthenticationResult Login(Shared.Models.DataTransferObjects.LoginMethodDTO method)
    {
        SentLogins.Add(method);

        if (LoginError is { } loginError)
            throw new RequestFailedException(loginError, LoginErrorDetails);

        switch (method)
        {
            case Shared.Models.DataTransferObjects.DeviceLoginDTO device:
                if (!Devices.TryGetValue(device.DeviceId, out var publicKey))
                    throw new RequestFailedException(ErrorCode.DeviceNotFound, null);
                var payload = Shared.Auth.LoginSignature.Payload(Shared.Auth.LoginSignature.DevicePurpose,
                    ActiveCoordinatorId, Nonce);
                return Shared.Auth.LoginSignature.Verify(publicKey, payload, device.Signature)
                    ? new AuthenticationResult(AuthResult.Success, LoggedInUser(), device.DeviceId)
                    : throw new RequestFailedException(ErrorCode.AuthFailed, null);
            case Shared.Models.DataTransferObjects.UsernameLoginDTO username when Challenge != null:
                _pendingDevice = Shared.Auth.LoginSignature.TryDecode(username.NewDevice.PublicKey);
                return new AuthenticationResult(AuthResult.SecondStageRequired, null, null, Challenge);
            case Shared.Models.DataTransferObjects.RegisterLoginDTO register:
                return AddDevice(register.NewDevice.PublicKey);
            case Shared.Models.DataTransferObjects.UsernameLoginDTO username:
                return AddDevice(username.NewDevice.PublicKey);
            case Shared.Models.DataTransferObjects.LoginCodeLoginDTO code:
                return AddDevice(code.NewDevice.PublicKey);
            case Shared.Models.DataTransferObjects.RecoveryLoginDTO recovery:
                return AddDevice(recovery.NewDevice.PublicKey);
            default:
                throw new RequestFailedException(ErrorCode.InvalidRequest, null);
        }
    }

    private AuthenticationResult AddDevice(string publicKey) =>
        AddDevice(Shared.Auth.LoginSignature.TryDecode(publicKey)!);

    private AuthenticationResult AddDevice(byte[] publicKey)
    {
        var deviceId = Guid.NewGuid();
        Devices[deviceId] = publicKey;
        return new AuthenticationResult(AuthResult.Success, LoggedInUser(), deviceId);
    }

    private AuthenticationResult FinishLogin(string? password, string? code)
    {
        SecondStageAnswers.Add((password, code));

        var isProven = Challenge != null
                       && (!Challenge.AsksPassword || password == AccountPassword)
                       && (!Challenge.AsksTwoFactorCode || code == TwoFactorCode);

        return isProven && _pendingDevice != null
            ? AddDevice(_pendingDevice)
            : throw new RequestFailedException(ErrorCode.AuthFailed, null);
    }

    private static Task<T> Fail<T>(ErrorCode code) => Task.FromException<T>(new RequestFailedException(code, null));

    private void Enter()
    {
        if (Interlocked.Increment(ref _runningCalls) > 1)
            Interlocked.Increment(ref _overlappingCalls);
    }

    private async Task<bool> CheckAsync(TimeSpan timeout)
    {
        Checks++;
        if (IsAnswering)
            return true;

        await Task.Delay(timeout);
        return false;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        switch (targetMethod!.Name)
        {
            case "ChangeChatCall":
                return CallHandler!((int)args![0]!, (Guid)args[1]!,
                    (Shared.Models.DataTransferObjects.ChatCallAction)args[2]!);
            case "add_ConnectionLost":
                _connectionLost += (Action<string>)args![0]!;
                return null;
            case "remove_ConnectionLost":
                _connectionLost -= (Action<string>)args![0]!;
                return null;
            case "add_EventReceived":
                _eventReceived += (Action<Client.Core.Coordinator.CoordinatorEvent>)args![0]!;
                return null;
            case "remove_EventReceived":
                _eventReceived -= (Action<Client.Core.Coordinator.CoordinatorEvent>)args![0]!;
                return null;
            case nameof(IDisposable.Dispose):
                return null;
            case nameof(ICoordinatorGateway.GetRoles):
                return Task.FromResult(Roles);
            case nameof(ICoordinatorGateway.CreateSession):
                CreatedSessions.Add((NewSessionModel)args![0]!);
                return Task.CompletedTask;
            case nameof(ICoordinatorGateway.ConnectWebSocketAsync):
                return ConnectAsync();
            case nameof(ICoordinatorGateway.DisconnectWebSocketAsync):
                return DisconnectAsync((bool)args![0]!);
            case nameof(ICoordinatorGateway.CheckConnectionAsync):
                return CheckAsync((TimeSpan)args![0]!);
            case nameof(ICoordinatorGateway.GetLoginChallengeAsync):
                Nonce = $"nonce-{++_challenges}";
                return Task.FromResult((Nonce, ActiveCoordinatorId));
            case nameof(ICoordinatorGateway.LoginAsync) when IsLoginStuck:
                return new TaskCompletionSource<AuthenticationResult>().Task;
            case nameof(ICoordinatorGateway.JoinHybridSession):
                return Task.FromResult<Client.Core.Sessions.Hybrid.TransportParameters?>(null);
            case nameof(ICoordinatorGateway.LeaveSession):
                return Task.CompletedTask;
            case nameof(ICoordinatorGateway.LoginAsync):
                try
                {
                    return Task.FromResult(Login((Shared.Models.DataTransferObjects.LoginMethodDTO)args![1]!));
                }
                catch (RequestFailedException exception)
                {
                    return Task.FromException<AuthenticationResult>(exception);
                }
            case nameof(ICoordinatorGateway.DeleteAccountAsync):
                return DeleteAccountError is { } deleteError
                    ? Task.FromException(new RequestFailedException(deleteError, null))
                    : Task.CompletedTask;
            case nameof(ICoordinatorGateway.LogoutAsync):
                return Task.CompletedTask;
            case nameof(ICoordinatorGateway.FinishLoginAsync):
                try
                {
                    return Task.FromResult(FinishLogin((string?)args![0], (string?)args[1]));
                }
                catch (RequestFailedException exception)
                {
                    return Task.FromException<AuthenticationResult>(exception);
                }
            case nameof(ICoordinatorGateway.SetAccountPassword):
                AccountPassword = (string?)args![1];
                Challenge = AccountPassword == null ? null : new LoginChallenge(true, false, false);
                return Task.FromResult(new AccountSecurity(AccountPassword != null, false, false, false, []));
            case nameof(ICoordinatorGateway.GetCoordinatorInfo):
                return Task.FromResult<CoordinatorSessionModel?>(new CoordinatorSessionModel
                {
                    Id = ActiveCoordinatorId, Name = "Test", Features = Features
                });
            case nameof(ICoordinatorGateway.GetUserRelations):
                return RelationsError is { } relationsError
                    ? Fail<IReadOnlyList<UserRelation>>(relationsError)
                    : Task.FromResult<IReadOnlyList<UserRelation>>(Relations.Values.ToList());
            case nameof(ICoordinatorGateway.GetReports):
                return GetReports();
            case nameof(ICoordinatorGateway.SetReportClosed):
                return Task.FromResult(Reports[(int)args![0]!] = Reports[(int)args[0]!] with
                {
                    ClosedAt = (bool)args[1]! ? DateTimeOffset.UtcNow : null
                });
            case nameof(ICoordinatorGateway.SetContact):
                return SetRelation((int)args![0]!, relation => relation with { IsContact = (bool)args[1]! });
            case nameof(ICoordinatorGateway.SetBlocked):
                return SetRelation((int)args![0]!, relation => relation with { IsBlocked = (bool)args[1]! });
            case nameof(ICoordinatorGateway.RegisterPushToken):
                Registered.Add(((string)args![0]!, (PushPlatform)args[1]!, (PushKey)args[2]!));
                return PushError is { } pushError ? Fail<string?>(pushError) : Task.FromResult<string?>(ReplyToken);
            case nameof(ICoordinatorGateway.UploadMedia):
                return UploadAsync((MediaUpload)args![0]!);
            case nameof(ICoordinatorGateway.SetAvatar):
                AvatarRequests.Add(((string?)args![0], (int?)args[1]));
                return AvatarError is { } avatarError
                    ? Fail<UserModel>(avatarError)
                    : Task.FromResult(new UserModel
                    {
                        Id = 1,
                        CoordinatorInstanceId = CoordinatorId,
                        Username = "alice",
                        AvatarUrl = args[0] == null ? null : $"/media/avatars/{args[0]}"
                    });
            case nameof(ICoordinatorGateway.SetGroupAvatar):
                GroupAvatarRequests.Add(((int)args![0]!, (string?)args[1]));
                return AvatarError is { } groupAvatarError ? Fail<object>(groupAvatarError) : Task.CompletedTask;
            case nameof(ICoordinatorGateway.SetUserFrozen):
                ModerationRequests.Add(((int)args![0]!, (bool)args[1]! ? UserState.Suspended : UserState.Normal));
                FreezeEnds.Add((DateTimeOffset?)args[2]);
                return Task.FromResult(new UserModel { Id = (int)args[0]!, CoordinatorInstanceId = CoordinatorId, Username = "bob" });
            case nameof(ICoordinatorGateway.GetBans):
                return Task.FromResult<IReadOnlyList<Shared.Models.DataTransferObjects.BanDTO>>(Bans.ToList());
            case nameof(ICoordinatorGateway.RevokeBan):
                RevokedBans.Add((Guid)args![0]!);
                return Task.CompletedTask;
            case nameof(ICoordinatorGateway.DeleteUser):
                ModerationRequests.Add(((int)args![0]!, null));
                return Task.CompletedTask;
            case nameof(ICoordinatorGateway.GetAllSessions):
                return Task.FromResult<(IDictionary<int, SessionModel>, SessionLayout)>((
                    ChatChanges.Keys.ToDictionary(id => id, SessionModel (id) => new ChatSessionModel
                    {
                        Id = id, Name = $"chat {id}", SessionType = SessionType.Chat, CreatorUserId = 1
                    }), SessionLayout.Empty));
            case nameof(ICoordinatorGateway.RequestChatHistoryPage):
                return Task.FromResult(HistoryPage((int)args![0]!));
            case nameof(ICoordinatorGateway.RequestChatChanges):
                return Task.FromResult(ChangesAfter((int)args![0]!, (long)args[1]!));
            case nameof(ICoordinatorGateway.UnregisterPushToken):
                Unregistered.Add((string)args![0]!);
                return PushError is { } unregisterError ? Fail<object>(unregisterError) : Task.CompletedTask;
            default:
                throw new NotSupportedException(targetMethod.Name);
        }
    }
}

public sealed class NoTrustedCertificates : ITrustedCertificatesRepository
{
    public Task<ServerCertificateModel?> GetAsync(string host, int port) => Task.FromResult<ServerCertificateModel?>(null);
    public Task<IReadOnlyList<ServerCertificateModel>> GetAllAsync() => Task.FromResult<IReadOnlyList<ServerCertificateModel>>([]);
    public Task SaveAsync(ServerCertificateModel certificate) => Task.CompletedTask;
    public Task BindCoordinatorAsync(string host, int port, string coordinatorId) => Task.CompletedTask;
    public Task RemoveAsync(string host, int port) => Task.CompletedTask;
}

public sealed class MemoryPushKeys : IPushKeysRepository
{
    public Dictionary<string, PushKey> Keys { get; } = [];

    public Task<PushKey?> GetByCoordinatorAsync(string coordinatorInstanceId) =>
        Task.FromResult(Keys.GetValueOrDefault(coordinatorInstanceId));

    public Task<PushKey?> GetByKeyIdAsync(string keyId) =>
        Task.FromResult(Keys.Values.FirstOrDefault(key => key.KeyId == keyId));

    public Task SaveAsync(PushKey key)
    {
        Keys[key.CoordinatorInstanceId] = key;
        return Task.CompletedTask;
    }

    public Dictionary<string, PushReplyTarget> ReplyTargets { get; } = [];

    public Task SetReplyTargetAsync(string coordinatorInstanceId, PushReplyTarget target)
    {
        if (Keys.ContainsKey(coordinatorInstanceId))
            ReplyTargets[coordinatorInstanceId] = target;
        return Task.CompletedTask;
    }

    public Task<PushReplyTarget?> GetReplyTargetAsync(string coordinatorInstanceId) =>
        Task.FromResult(ReplyTargets.GetValueOrDefault(coordinatorInstanceId));

    public Task RemoveAsync(string coordinatorInstanceId)
    {
        Keys.Remove(coordinatorInstanceId);
        ReplyTargets.Remove(coordinatorInstanceId);
        return Task.CompletedTask;
    }
}

public sealed class FixedPushToken(string? token) : IPushTokenProvider
{
    public string? Token { get; set; } = token;
    public PushPlatform Platform => PushPlatform.Android;
    public event Action<string>? TokenChanged;

    public Task<string?> GetTokenAsync() => Task.FromResult(Token);

    public void Replace(string token)
    {
        Token = token;
        TokenChanged?.Invoke(token);
    }
}
