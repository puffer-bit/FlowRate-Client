using System.Reactive.Linq;
using Client.Application.Coordinator;
using Client.Core.Coordinator;
using Client.Core.Sessions;
using Client.Core.Users;
using Client.ViewModels.Sessions.Chat;
using Avalonia.Threading;
using ReactiveUI;
using Shared.Enums;
using Xunit;

namespace Client.Application.Tests;

public sealed class PrivateChatTests
{
    [Theory]
    [InlineData(ChatKind.Direct)]
    [InlineData(ChatKind.Group)]
    public void PrivatePermissions_IgnoreServerAdministrator_AndRequireMembership(ChatKind kind)
    {
        var chat = Model(kind, 1, 2);
        var roles = new[] { new RoleModel(1, "@everyone", null, 0, Permission.Administrator, true, 0) };
        Assert.False(new CoordinatorPermissions(roles, [], 99).HasIn(chat, Permission.ViewSessions));
        var member = new CoordinatorPermissions([], [], 2);
        Assert.True(member.HasIn(chat, Permission.ViewSessions | Permission.SendMessages | Permission.AttachFiles));
        Assert.False(member.HasIn(chat, Permission.ManageSessions));
        Assert.Equal(kind == ChatKind.Group, new CoordinatorPermissions([], [], 1).HasIn(chat, Permission.ManageSessions));
    }

    [Fact]
    public Task DirectChatHeaderUsesPeerProfileAndNeverSubscribesToViewers() => TestUiThread.RunAsync(() =>
    {
        var isBlocked = false;
        Action? relationsChanged = null;
        var session = ChatHistoryWindowTests.Proxy<ICoordinatorSession>((method, args) => method switch
        {
            nameof(ICoordinatorSession.GetCurrentUser) => new UserModel { Id = 1, Username = "Me", CoordinatorInstanceId = "server" },
            nameof(ICoordinatorSession.GetUser) => Task.FromResult<UserModel?>(new UserModel { Id = 2, Username = "Peer", AvatarUrl = "/avatar/2", CoordinatorInstanceId = "server" }),
            nameof(ICoordinatorSession.GetChatTypingUsers) => new Dictionary<int, DateTimeOffset>(),
            "get_Permissions" => new CoordinatorPermissions([], [], 1),
            "get_ConnectionStatus" => CoordinatorState.Connected,
            "get_CurrentCall" => null,
            "get_ChatCalls" => new Dictionary<int, Shared.Models.DataTransferObjects.ChatCallDTO>(),
            "add_UserRelationsChanged" => relationsChanged += (Action)args![0]!,
            "get_UserRelations" => Array.Empty<UserRelation>(),
            _ when method.StartsWith("add_") || method.StartsWith("remove_") => null,
            "get_HasUserRelations" => true,
            nameof(ICoordinatorSession.IsBlocked) => isBlocked,
            nameof(ICoordinatorSession.IsContact) => false,
            _ => throw new InvalidOperationException(method)
        });
        var cache = ChatHistoryWindowTests.Proxy<Client.Application.Chat.IChatCache>((_, _) => null);
        var caches = ChatHistoryWindowTests.Proxy<Client.Application.Chat.IChatCacheStore>((_, _) => cache);
        var media = ChatHistoryWindowTests.Proxy<Client.Application.Ports.IMediaCache>((_, _) => null);
        var profiles = new List<int>();
        using var users = ReactiveCommand.Create<int>(profiles.Add);
        using var chat = new ActiveChatSessionVM(Model(ChatKind.Direct, 1, 2), session,
            new Client.ViewModels.Sessions.ChatSessionServices(caches, null!, null!, null!, media),
            new Client.Application.Chat.ChatReadTracker(), users);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(chat.StatusBar.Viewers);
        Assert.False(chat.StatusBar.HasViewers);
        Assert.Equal("Peer", chat.StatusBar.Name);
        Assert.Equal("/avatar/2", chat.StatusBar.AvatarUrl);
        chat.StatusBar.OpenInfoCommand.Execute().Wait();
        Assert.Equal(new[] { 2 }, profiles);

        Assert.False(chat.StatusBar.IsPeerBlocked);
        isBlocked = true;
        relationsChanged!();
        Dispatcher.UIThread.RunJobs();
        Assert.True(chat.StatusBar.IsPeerBlocked);
    });

    private static ChatSessionModel Model(ChatKind kind, params int[] members) => new()
    {
        Id = 7, Name = "Chat", SessionType = SessionType.Chat,
        CreatorUserId = 1, OwnerUserId = 1, Kind = kind, MemberIds = members
    };
}
