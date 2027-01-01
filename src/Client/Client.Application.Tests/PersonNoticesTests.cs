using Client.Core.Push;
using Client.Services;
using Client.ViewModels.Notifications;
using Xunit;

namespace Client.Application.Tests;

public sealed class PersonNoticesTests
{
    private static PushPayload Message(string text) =>
        new("coordinator", 1, "Chat", 1, 2, "Alice", text, PushAttachmentKind.None, 0);

    [Fact]
    public Task OnlyWhatIsFromPeople_IsListed_UntilItIsGone() => TestUiThread.RunAsync(() =>
    {
        var service = new NotificationService();
        service.ShowActions("Incoming call", "Alice", "Accept", () => Task.CompletedTask, "Decline", () => Task.CompletedTask,
            sender: new ToastSender("Alice", null, "Incoming call"));
        using var notices = new PersonNotices(service);

        // A call that rings already is not missed
        Assert.Equal("Alice", Assert.Single(notices.Items).Sender!.Name);

        service.Show(NotificationType.Error, "No connection", lifetime: TimeSpan.Zero);
        service.Show(NotificationType.Info, "Bob pokes you", "Hey", TimeSpan.Zero, new ToastSender("Bob", null, "Hey"));
        Assert.Equal(["Alice", "Bob"], notices.Items.Select(item => item.Sender!.Name));
    });

    [Fact]
    public Task OldMessages_MakeRoom_ButNotTheCall() => TestUiThread.RunAsync(() =>
    {
        var service = new NotificationService();
        using var notices = new PersonNotices(service);
        var call = service.ShowActions("Incoming call", "Alice", "Accept", () => Task.CompletedTask, "Decline",
            () => Task.CompletedTask, sender: new ToastSender("Alice", null, "Incoming call"));

        for (var i = 1; i <= 6; i++)
            notices.AddMessage(Message($"{i}"));

        Assert.False(call.IsLeaving);
        Assert.Equal(["Incoming call", "3", "4", "5", "6"],
            notices.Items.Where(item => !item.IsLeaving).Select(item => item.Sender!.Text));
        // The messages are not added to the notifications of the main window
        Assert.Same(call, Assert.Single(service.Notifications));
    });
}
