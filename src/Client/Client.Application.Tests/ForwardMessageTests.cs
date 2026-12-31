using System.Reactive.Linq;
using System.Windows.Input;
using Avalonia.Threading;
using Client.Application.Tests.Fakes;
using Client.Core.Chat;
using Client.Core.Coordinator;
using Client.Core.Sessions;
using Client.ViewModels.People;
using Client.ViewModels.Sessions.Chat;
using Client.ViewModels.Sessions.Forward;
using Client.ViewModels.Sessions.List;
using ReactiveUI;
using Shared.Enums;
using Xunit;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.Application.Tests;

public sealed class ForwardMessageTests
{
    private readonly PeopleServer _server = new();
    private bool _isClosed;

    private static ChatMessageModel Message(bool withImage = false, int? forwardedFrom = null, int senderId = 2,
        bool isMine = false, string? text = "hello") => new()
    {
        Id = 30, ChatId = 20, SenderUserId = senderId, IsMine = isMine, ForwardedFromUserId = forwardedFrom,
        SentTime = DateTimeOffset.UtcNow, TextContent = text == null ? null : new ChatTextContent { Text = text },
        Images = withImage ? [new ChatImageContent { Id = 1, FileName = "cat.png", Size = 1, MimeType = "image/png", Width = 1, Height = 1 }] : [],
        Files = [], Reactions = []
    };

    private ChatSessionVM Chat(int id, string name, ChatKind kind = ChatKind.ServerChannel, int[]? members = null,
        bool isReadOnly = false, bool attachments = true)
    {
        var sessions = ReactiveCommand.Create<SessionModel>(_ => { });
        var ids = ReactiveCommand.Create<int>(_ => { });
        return new ChatSessionVM(new ChatSessionModel
        {
            Id = id, Name = name, SessionType = SessionType.Chat, CreatorUserId = 1, OwnerUserId = 1, Kind = kind,
            MemberIds = members ?? [], IsReadOnly = isReadOnly, IsAttachmentsAllowed = attachments
        }, sessions, ids, ids, sessions, ids) { IsBlocked = _server.Session.IsBlocked };
    }

    private ForwardMessageVM Open(ForwardTargets targets)
    {
        var window = new ForwardMessageVM(_server.Session, new ForwardSource(Message(), "Ann", "hello"), targets)
        {
            RateLimitPause = TimeSpan.Zero
        };
        window.CloseWindow.RegisterHandler(context =>
        {
            _isClosed = true;
            context.SetOutput(RxVoid.Default);
        });
        return window;
    }

    private ForwardTargets Channels(int count) => new([],
        Enumerable.Range(1, count).Select(id => new ForwardTargetVM(Chat(id, $"channel {id}"))).ToList(), []);

    private static ForwardTargetVM Row(ForwardMessageVM window, string name) =>
        window.Rows.OfType<ForwardTargetVM>().Single(target => target.Name == name);

    private static bool CanSend(ForwardMessageVM window)
    {
        Dispatcher.UIThread.RunJobs();
        return ((ICommand)window.SendCommand).CanExecute(null);
    }

    private static void Send(ForwardMessageVM window)
    {
        // The command hears that its last run has ended a moment later, through the scheduler
        Assert.True(SpinWait.SpinUntil(() => CanSend(window), TimeSpan.FromSeconds(5)));
        window.SendCommand.Execute().Wait();
    }

    [Fact]
    public Task Targets_AreTheChatsThatTakeTheMessage_AndContactsWithoutAChat() => TestUiThread.RunAsync(() =>
    {
        _server.AddContact(2, "Ann");
        _server.AddContact(3, "Bob");
        _server.AddBlocked(4, "Eve");
        ChatSessionVM[] chats =
        [
            Chat(1, "Ann", ChatKind.Direct, [1, 2]), Chat(2, "Eve", ChatKind.Direct, [1, 4]),
            Chat(3, "Group", ChatKind.Group, [1, 2, 3]), Chat(4, "Left", ChatKind.Group, [2, 3])
        ];
        ChatSessionVM[] channels = [Chat(5, "general"), Chat(6, "news", isReadOnly: true), Chat(7, "text", attachments: false)];

        var targets = ForwardTargets.Find(_server.Session, Message(), chats, channels);
        Assert.Equal(["Ann", "Group"], targets.Chats.Select(target => target.Name));
        Assert.Equal(["general", "text"], targets.Channels.Select(target => target.Name));
        Assert.Equal(["Bob"], targets.Contacts.Select(target => target.Name));

        targets = ForwardTargets.Find(_server.Session, Message(withImage: true), chats, channels);
        Assert.Equal(["general"], targets.Channels.Select(target => target.Name));

        _server.Permissions = new CoordinatorPermissions(
            [new RoleModel(1, "@everyone", null, 0, Permission.ViewSessions, true, 0)], [], 1);
        targets = ForwardTargets.Find(_server.Session, Message(), chats, channels);
        Assert.Empty(targets.Channels);
        Assert.Equal(2, targets.Chats.Count);
    });

    [Fact]
    public Task TheComment_GoesBeforeTheMessage_ToEveryPickedChat() => TestUiThread.RunAsync(() =>
    {
        using var window = Open(Channels(3));
        Assert.False(CanSend(window));
        window.PickCommand.Execute(Row(window, "channel 1")).Wait();
        window.PickCommand.Execute(Row(window, "channel 3")).Wait();
        window.Comment = " look ";

        Send(window);

        Assert.Equal([(1, "look"), (1, "forward 20/30"), (3, "look"), (3, "forward 20/30")], _server.Written);
        Assert.Equal(["channel 1", "channel 3"], window.Sent.Select(target => target.Name));
        Assert.True(_isClosed);
    });

    [Fact]
    public Task AContact_GetsAChatFirst() => TestUiThread.RunAsync(() =>
    {
        _server.AddContact(2, "Ann");
        using var window = Open(ForwardTargets.Find(_server.Session, Message(), [], []));
        window.PickCommand.Execute(Row(window, "Ann")).Wait();

        Send(window);

        var options = (NewChatSessionOptions)Assert.Single(_server.Created).Options;
        Assert.Equal(ChatKind.Direct, options.Kind);
        Assert.Equal([2], options.MemberIds);
        Assert.Equal([(7, "forward 20/30")], _server.Written);
    });

    [Fact]
    public Task AfterAFailure_OnlyTheRestGoesAgain() => TestUiThread.RunAsync(() =>
    {
        _server.ForwardError = chat => chat == 2 ? ErrorCode.InsufficientPermissions : null;
        using var window = Open(Channels(3));
        for (var id = 1; id <= 3; id++)
            window.PickCommand.Execute(Row(window, $"channel {id}")).Wait();
        window.Comment = "look";

        Send(window);
        Assert.False(_isClosed);
        Assert.Contains("channel 2", window.Error);
        Assert.Equal(1, window.PickedCount);
        Assert.False(Row(window, "channel 1").CanPick);

        _server.Written.Clear();
        _server.ForwardError = _ => null;
        Send(window);

        // The comment is there already, and the repeat is the same message for the server
        Assert.Equal([(2, "forward 20/30")], _server.Written);
        Assert.Equal(_server.ForwardIds[1], _server.ForwardIds[3]);
        Assert.Equal(3, window.Sent.Count);
        Assert.True(_isClosed);
    });

    [Fact]
    public Task AFailureOfTheMessageItself_StopsAtOnce() => TestUiThread.RunAsync(() =>
    {
        _server.ForwardError = _ => ErrorCode.StorageFull;
        using var window = Open(Channels(3));
        window.PickCommand.Execute(Row(window, "channel 1")).Wait();
        window.PickCommand.Execute(Row(window, "channel 2")).Wait();

        Send(window);

        Assert.Single(_server.ForwardIds);
        Assert.Equal(2, window.PickedCount);
        Assert.NotNull(window.Error);
    });

    [Fact]
    public Task WhenTheServerTakesNoMore_TheRestWaits() => TestUiThread.RunAsync(async () =>
    {
        var refusals = 2;
        _server.ForwardError = _ => refusals-- > 0 ? ErrorCode.RateLimited : null;
        using var window = Open(Channels(1));
        window.PickCommand.Execute(Row(window, "channel 1")).Wait();
        Assert.True(CanSend(window));

        await window.SendCommand.Execute();

        Assert.Equal(3, _server.ForwardIds.Count);
        Assert.Single(_server.ForwardIds.Distinct());
        Assert.True(_isClosed);
    });

    [Fact]
    public Task NoMoreThanTenChats_CanBePicked() => TestUiThread.RunAsync(() =>
    {
        using var window = Open(Channels(11));
        for (var id = 1; id <= 10; id++)
            window.PickCommand.Execute(Row(window, $"channel {id}")).Wait();
        Assert.False(Row(window, "channel 11").CanPick);

        window.PickCommand.Execute(Row(window, "channel 4")).Wait();
        Assert.True(Row(window, "channel 11").CanPick);
    });

    [Fact]
    public Task TheSearch_KeepsWhatIsPicked() => TestUiThread.RunAsync(() =>
    {
        using var window = Open(Channels(3));
        window.Search = "CHANNEL 2";
        Assert.Single(window.Rows.OfType<PersonGroupVM>());
        window.PickFirst();
        window.Search = "nothing";
        Assert.True(window.IsEmpty);
        window.Search = "";

        Assert.True(Row(window, "channel 2").IsPicked);
        Assert.Equal(1, window.PickedCount);
    });

    [Theory]
    [InlineData(2, null, false, false, true)]
    [InlineData(2, null, false, true, false)]
    [InlineData(3, 2, false, false, true)]
    [InlineData(3, 2, false, true, true)]
    [InlineData(1, 2, true, false, false)]
    [InlineData(3, 4, false, false, false)]
    public void AMessageOfABlockedAuthor_IsHiddenHoweverItComes(int senderId, int? authorId, bool isMine, bool isDirect,
        bool isHidden) =>
        Assert.Equal(isHidden, Message(forwardedFrom: authorId, senderId: senderId, isMine: isMine)
            .IsFromBlocked(id => id == 2, isDirect));

    [Fact]
    public Task AForwardedMessage_IsNotEdited_AndOpensItsAuthor() => TestUiThread.RunAsync(() =>
    {
        var profiles = new List<int>();
        var forwarded = new List<ChatMessageVM>();
        using var messages = ReactiveCommand.Create<ChatMessageModel>(_ => { });
        using var ids = ReactiveCommand.Create<int>(_ => { });
        using var users = ReactiveCommand.Create<int>(profiles.Add);
        var isAvailable = false;
        ChatMessageVM Row(ChatMessageModel model) => new(model, 1, messages, ids, messages, messages, users,
            _ => Task.FromResult(true))
        {
            Forward = message => { forwarded.Add(message); return Task.CompletedTask; },
            IsForwardingAvailable = () => isAvailable
        };

        Assert.True(Row(Message(senderId: 1, isMine: true)).CanEdit);
        var row = Row(Message(forwardedFrom: 5, senderId: 1, isMine: true));
        Assert.False(row.CanEdit);
        Assert.Same(row, row.WithForwarded);
        row.OpenForwardedProfile();
        row.IsForwardedFromDeleted = true;
        row.OpenForwardedProfile();
        Assert.Equal([5], profiles);

        Assert.False(row.CanForward);
        isAvailable = true;
        Assert.True(row.CanForward);
        Assert.False(Row(Message(text: null)).CanForward);
    });
}
