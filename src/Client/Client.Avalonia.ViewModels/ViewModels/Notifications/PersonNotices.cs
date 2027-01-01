using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using Client.Core.Push;
using Client.Services;

namespace Client.ViewModels.Notifications;

/// <summary>
/// What people want of us, for the overlay: the calls and the pokes among the notifications of the application, and the
/// messages, which are no notifications in the main window. UI thread.
/// </summary>
public sealed class PersonNotices : IDisposable
{
    // More would cover the game: the oldest message leaves for a new one
    private const int MaxMessages = 4;
    private static readonly TimeSpan MessageLifetime = TimeSpan.FromSeconds(5);

    private readonly INotifyCollectionChanged _source;

    public PersonNotices(INotificationService notifications)
    {
        _source = notifications.Notifications;
        _source.CollectionChanged += OnNotificationsChanged;

        foreach (var toast in notifications.Notifications)
            Add(toast);
    }

    /// <summary>The newest last. All of them have a <see cref="ToastVM.Sender"/>.</summary>
    public ObservableCollection<ToastVM> Items { get; } = [];

    public void AddMessage(PushPayload message)
    {
        var text = MessagePreview.Of(message);
        var toast = new ToastVM(NotificationType.Info, message.SenderName, text, gone => Items.Remove(gone))
        {
            Sender = new ToastSender(message.SenderName, message.SenderAvatarUrl, text),
            IsMessage = true
        };

        Items.Add(toast);
        foreach (var old in Items.Where(item => item is { IsMessage: true, IsLeaving: false }).SkipLast(MaxMessages).ToList())
            _ = old.CloseAsync();

        toast.StartLifetime(MessageLifetime);
    }

    public void Dispose() => _source.CollectionChanged -= OnNotificationsChanged;

    private void Add(ToastVM toast)
    {
        if (toast.Sender != null)
            Items.Add(toast);
    }

    private void OnNotificationsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var gone in e.OldItems?.OfType<ToastVM>() ?? [])
            Items.Remove(gone);
        foreach (var added in e.NewItems?.OfType<ToastVM>() ?? [])
            Add(added);
    }
}
