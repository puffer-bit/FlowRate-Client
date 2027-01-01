using System.Reactive.Linq;
using System.Windows.Input;
using Avalonia.Threading;
using Client.Application.Tests.Fakes;
using Client.Core.Chat;
using Client.Services;
using Client.ViewModels.Sessions.Chat;
using Client.ViewModels.Sessions.Forward;
using Shared.Enums;
using Xunit;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.Application.Tests;

public sealed class ShareContentTests
{
    private readonly PeopleServer _server = new();
    private readonly List<ChatOutgoingMessage> _sent = [];
    private bool _isClosed;

    public ShareContentTests()
    {
        _server.AddContact(2, "Ann");
        _server.AddContact(3, "Bob");
    }

    private ShareContentVM Open(string? text, int files = 0)
    {
        var window = new ShareContentVM(_server.Session,
            new SharedContent(text, Enumerable.Range(1, files).Select(File).ToList()),
            () => ForwardTargets.Find(_server.Session, files > 0, [], []),
            (file, _) => new ChatAttachmentVM(file, false, null!), _sent.Add);
        window.CloseWindow.RegisterHandler(context =>
        {
            _isClosed = true;
            context.SetOutput(RxVoid.Default);
        });
        return window;
    }

    private static PickedFile File(int id) =>
        new($"{id}.txt", $"content://files/{id}", 5, () => Task.FromResult<Stream>(new MemoryStream()));

    private static ForwardTargetVM Row(ShareContentVM window, string name) =>
        window.Rows.OfType<ForwardTargetVM>().Single(target => target.Name == name);

    private static void Send(ShareContentVM window)
    {
        Assert.True(SpinWait.SpinUntil(() =>
        {
            Dispatcher.UIThread.RunJobs();
            return ((ICommand)window.SendCommand).CanExecute(null);
        }, TimeSpan.FromSeconds(5)));
        window.SendCommand.Execute().Wait();
    }

    [Fact]
    public Task EveryPickedChat_GetsTheCommentTheTextAndFilesOfItsOwn() => TestUiThread.RunAsync(() =>
    {
        using var window = Open("https://example.com", files: 2);
        window.Pick(Row(window, "Ann"));
        window.Pick(Row(window, "Bob"));
        window.Comment = " look ";

        Send(window);

        Assert.Equal(2, _sent.Count);
        Assert.All(_sent, message => Assert.Equal("look\nhttps://example.com", message.TextContent?.Text));
        Assert.All(_sent, message => Assert.Equal(["1.txt", "2.txt"], message.Attachments.Select(file => file.FileName)));
        // Each chat uploads the files itself, and giving one message up must not touch the other
        Assert.Empty(_sent[0].Attachments.Intersect(_sent[1].Attachments));
        Assert.NotEqual(_sent[0].ClientMessageId, _sent[1].ClientMessageId);
        Assert.Equal(2, _server.Created.Count);
        Assert.True(_isClosed);
    });

    [Fact]
    public Task FilesWithoutWords_GoWithoutAText() => TestUiThread.RunAsync(() =>
    {
        using var window = Open(null, files: 11);
        Assert.NotNull(window.Error);
        window.Pick(Row(window, "Ann"));

        Send(window);

        var message = Assert.Single(_sent);
        Assert.Null(message.TextContent);
        Assert.Equal(10, message.Attachments.Count);
    });

    [Fact]
    public Task ACommentThatDoesNotFit_GoesBefore() => TestUiThread.RunAsync(() =>
    {
        var text = new string('a', ChatTextContent.MaxLength);
        using var window = Open(text, files: 1);
        window.Pick(Row(window, "Ann"));
        window.Comment = "look";

        Send(window);

        Assert.Equal(["look", text], _sent.Select(message => message.TextContent?.Text));
        Assert.Empty(_sent[0].Attachments);
        Assert.Single(_sent[1].Attachments);
    });

    [Fact]
    public Task AChatThatCannotBeMade_StaysPicked() => TestUiThread.RunAsync(() =>
    {
        _server.CreateError = ErrorCode.InsufficientPermissions;
        using var window = Open("hi");
        window.Pick(Row(window, "Ann"));

        Send(window);

        Assert.Empty(_sent);
        Assert.False(_isClosed);
        Assert.Contains("Ann", window.Error);
        Assert.Equal(1, window.PickedCount);
    });

    [Fact]
    public Task ContactsThatComeLater_KeepWhatIsPicked() => TestUiThread.RunAsync(() =>
    {
        using var window = Open("hi");
        window.Pick(Row(window, "Ann"));
        _server.AddContact(4, "Cat");

        _server.Session.SetContact(3, true);
        Dispatcher.UIThread.RunJobs();

        Assert.True(Row(window, "Ann").IsPicked);
        Assert.False(Row(window, "Cat").IsPicked);
        Assert.Equal(1, window.PickedCount);
    });

    [Fact]
    public void OnlyTheNewestContent_Waits()
    {
        IncomingShares.Post(new SharedContent("first", []));
        IncomingShares.Post(new SharedContent("second", []));

        Assert.Equal("second", IncomingShares.Take()?.Text);
        Assert.Null(IncomingShares.Take());
        Assert.False(IncomingShares.HasPending);
    }
}
