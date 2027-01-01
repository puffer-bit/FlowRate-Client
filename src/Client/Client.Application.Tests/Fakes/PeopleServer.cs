using System.Reflection;
using Client.Application.Coordinator;
using Client.Core.Coordinator;
using Client.Core.Moderation;
using Client.Core.Sessions;
using Client.Core.Users;
using Shared.Enums;
using Shared.Enums.User;

namespace Client.Application.Tests.Fakes;

/// <summary>
/// A session of the user 1 on a server with some users: contacts, blocked ones and others found by a search.
/// </summary>
public sealed class PeopleServer
{
    private readonly Dictionary<int, UserModel> _users = [];
    private readonly Dictionary<int, UserRelation> _relations = [];

    public ICoordinatorSession Session { get; }
    public bool HasRelations { get; set; } = true;
    public List<(string Query, int Limit)> Searches { get; } = [];
    public List<NewSessionModel> Created { get; } = [];
    public ErrorCode? CreateError { get; set; }

    /// <summary>What was written to chats in the order it came: the chat, and the text or "forward" with the message.</summary>
    public List<(int ChatId, string What)> Written { get; } = [];
    public List<Guid> ForwardIds { get; } = [];

    /// <summary>Why a forwarded message is refused, by its chat; asked at every attempt.</summary>
    public Func<int, ErrorCode?> ForwardError { get; set; } = _ => null;
    public (int GroupId, string Name, int[] Members, int Owner)? Changed { get; private set; }

    public CoordinatorPermissions Permissions { get; set; } =
        new([new RoleModel(1, "@everyone", null, 0, Permission.Default, true, 0)], [], 1);

    public event Action? RelationsChanged;

    public PeopleServer()
    {
        Session = DispatchProxy.Create<ICoordinatorSession, Proxy>();
        ((Proxy)(object)Session).Server = this;
        Add(1, "Me");
    }

    public UserModel Add(int id, string name, UserStatus status = UserStatus.Online) => _users[id] = new UserModel
    {
        Id = id, Username = name, CoordinatorInstanceId = "server", Status = status
    };

    public UserModel AddContact(int id, string name, UserStatus status = UserStatus.Online)
    {
        var user = Add(id, name, status);
        _relations[id] = new UserRelation(user, true, false);
        return user;
    }

    public UserModel AddBlocked(int id, string name)
    {
        var user = Add(id, name);
        _relations[id] = new UserRelation(user, false, true);
        return user;
    }

    public Dictionary<int, Report> Reports { get; } = [];
    public event Action? ReportsChanged;
    public bool IsReportsFollowed => ReportsChanged != null;

    /// <summary>What was reported, and why the next report or change of one is refused.</summary>
    public List<string> Sent { get; } = [];
    public ErrorCode? ReportError { get; set; }

    private Task<RequestResult> Report(string what)
    {
        if (ReportError is { } error)
            return Task.FromResult<RequestResult>(error);
        Sent.Add(what);
        return Task.FromResult(RequestResult.Success);
    }

    private Task<RequestResult> Change(int id, Func<Report, Report> change)
    {
        if (ReportError is { } error)
            return Task.FromResult<RequestResult>(error);
        Reports[id] = change(Reports[id]);
        ReportsChanged?.Invoke();
        return Task.FromResult(RequestResult.Success);
    }

    private Task<RequestResult> Change(int id, Func<UserRelation, UserRelation> change)
    {
        _relations[id] = change(_relations.GetValueOrDefault(id, new UserRelation(_users[id], false, false)));
        RelationsChanged?.Invoke();
        return Task.FromResult(RequestResult.Success);
    }

    private Task<IReadOnlyList<UserModel>> Search(string query, int limit)
    {
        Searches.Add((query, limit));
        return Task.FromResult<IReadOnlyList<UserModel>>(_users.Values
            .Where(user => user.Username.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(limit).ToList());
    }

    private Task<RequestResult<SessionModel>> Create(NewSessionModel session)
    {
        Created.Add(session);
        if (CreateError is { } error)
            return Task.FromResult(new RequestResult<SessionModel>(error));
        var options = session.Options as NewChatSessionOptions;
        return Task.FromResult(new RequestResult<SessionModel>(new ChatSessionModel
        {
            Id = 7, Name = session.Name, SessionType = SessionType.Chat, CreatorUserId = 1, OwnerUserId = 1,
            Kind = options?.Kind ?? default, MemberIds = [1, .. options?.MemberIds ?? []]
        }));
    }

    private object? Answer(string method, object?[] args)
    {
        switch (method)
        {
            case nameof(ICoordinatorSession.GetCurrentUser): return _users[1];
            case "get_HasUserRelations": return HasRelations;
            case "get_UserRelations": return _relations.Values.Where(relation => !relation.IsEmpty).ToList();
            case nameof(ICoordinatorSession.IsContact): return _relations.GetValueOrDefault((int)args[0]!)?.IsContact == true;
            case nameof(ICoordinatorSession.IsBlocked): return _relations.GetValueOrDefault((int)args[0]!)?.IsBlocked == true;
            case nameof(ICoordinatorSession.SetContact):
                return Change((int)args[0]!, relation => relation with { IsContact = (bool)args[1]! });
            case nameof(ICoordinatorSession.SetBlocked):
                return Change((int)args[0]!, relation => relation with { IsBlocked = (bool)args[1]! });
            case nameof(ICoordinatorSession.SearchUsers): return Search((string)args[0]!, (int)args[1]!);
            case nameof(ICoordinatorSession.CreateConversation): return Create((NewSessionModel)args[0]!);
            case nameof(ICoordinatorSession.SendChatMessage):
                var message = (Client.Core.Chat.NewChatMessage)args[0]!;
                Written.Add((message.ChatId, message.TextContent!.Text));
                return Task.FromResult(new RequestResult<Client.Core.Chat.ChatMessageModel?>((Client.Core.Chat.ChatMessageModel?)null));
            case nameof(ICoordinatorSession.ForwardChatMessage):
                ForwardIds.Add((Guid)args[3]!);
                if (ForwardError((int)args[0]!) is { } refusal)
                    return Task.FromResult<RequestResult>(refusal);
                Written.Add(((int)args[0]!, $"forward {args[1]}/{args[2]}"));
                return Task.FromResult(RequestResult.Success);
            case "get_Permissions": return Permissions;
            case "get_HasReports": return true;
            case "get_Reports": return Reports.Values.ToList();
            case "add_ReportsChanged": ReportsChanged += (Action)args[0]!; return null;
            case "remove_ReportsChanged": ReportsChanged -= (Action)args[0]!; return null;
            case "add_PermissionsChanged" or "remove_PermissionsChanged": return null;
            case nameof(ICoordinatorSession.ReportMessage):
                return Report($"message {args[0]}/{args[1]} {args[2]} {args[3]}");
            case nameof(ICoordinatorSession.ReportUser):
                return Report($"user {args[0]} {args[1]} {args[2]}");
            case nameof(ICoordinatorSession.SetReportClosed):
                return Change((int)args[0]!, report => report with { ClosedAt = (bool)args[1]! ? DateTimeOffset.UtcNow : null });
            case nameof(ICoordinatorSession.DeleteReportedMessage):
                return Change((int)args[0]!, report => report with { Message = report.Message! with { IsDeleted = true } });
            case nameof(ICoordinatorSession.DownloadReportPreview):
                return Task.FromResult(Client.Core.Chat.MediaTransferResult.NotFound);
            case nameof(ICoordinatorSession.IsUserDeleted): return !_users.ContainsKey((int)args[0]!);
            case nameof(ICoordinatorSession.GetUsers):
                return Task.FromResult<IReadOnlyDictionary<int, UserModel>>(((IEnumerable<int>)args[0]!)
                    .Where(_users.ContainsKey).ToDictionary(id => id, id => _users[id]));
            case nameof(ICoordinatorSession.ChangeGroup):
                Changed = ((int)args[0]!, (string)args[1]!, ((IEnumerable<int>)args[2]!).ToArray(), (int)args[3]!);
                return Task.FromResult(RequestResult.Success);
            case "add_UserRelationsChanged": RelationsChanged += (Action)args[0]!; return null;
            case "remove_UserRelationsChanged": RelationsChanged -= (Action)args[0]!; return null;
            case "add_UserUpdated" or "remove_UserUpdated": return null;
            default: throw new NotSupportedException(method);
        }
    }

    public class Proxy : DispatchProxy
    {
        public PeopleServer Server { get; set; } = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args) => Server.Answer(method!.Name, args ?? []);
    }
}
