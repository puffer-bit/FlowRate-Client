using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Client.Services;
using Client.ViewModels.Notifications;
using Client.Views.Overlay;

namespace Client.Avalonia.Overlay.Preview;

/// <summary>Made-up notifications in the view models of the client. UI thread.</summary>
internal sealed class SampleNotifications
{
    private const int CallerId = 3;
    private const string CallerName = "Максим";
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(5);

    // The users are the ones of SampleMembers, so that the avatars are the same
    private static readonly (int UserId, string Name, string Text)[] Messages =
    [
        (2, "Aurora", "Го ещё одну катку?"),
        (5, "Лиса", "Я на минуту, начинайте без меня"),
        (8, "PixelFox", "Look at the left side of the map, there is a much shorter way to the point, and nobody ever watches it"),
        (10, "Nightowl", "👍")
    ];

    private int _shown;

    public ObservableCollection<OverlayNotice> Notices { get; } = [];

    public void ShowMessage()
    {
        var (userId, name, text) = Messages[_shown++ % Messages.Length];
        Add(NotificationType.Info, userId, name, text).StartLifetime(Lifetime);
    }

    /// <summary>Stays until it is answered, as a call does in the client.</summary>
    public void ShowCall()
    {
        ToastVM? toast = null;
        toast = Add(NotificationType.Info, CallerId, CallerName, "Incoming call", call => call.SetActions(
            "Accept", () => AnswerAsync("You are in the call"), "Decline", () => AnswerAsync("Call declined"),
            "ChatCallStartedIcon", "ChatCallEndedIcon"));

        async Task AnswerAsync(string answer)
        {
            await toast!.CloseAsync();
            Add(NotificationType.Success, CallerId, CallerName, answer).StartLifetime(Lifetime);
        }
    }

    private ToastVM Add(NotificationType type, int userId, string name, string text, Action<ToastVM>? prepare = null)
    {
        var toast = new ToastVM(type, name, text, gone => Notices.Remove(Notices.First(notice => notice.Toast == gone)));
        prepare?.Invoke(toast);
        Notices.Add(new OverlayNotice(toast, name, SampleAvatars.Url(userId)));
        return toast;
    }
}
