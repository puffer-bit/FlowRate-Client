using System;
using Client.Avalonia.Localization;
using Client.Core.Chat;
using ReactiveUI;

namespace Client.ViewModels.Sessions.Chat;

/// <summary>
/// The read receipt of an own message in a direct chat or a group, and the list of who read it.
/// </summary>
/// <param name="message">The message as it is now; the owner tells this part when it changes.</param>
public sealed class MessageDeliveryVM(Func<ChatMessageModel> message) : ReactiveObject
{
    /// <summary>Set by the chat; None for messages of others, system messages and server channels.</summary>
    public ChatDeliveryStatus Status
    {
        get;
        set
        {
            if (field == value)
                return;
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(HasStatus));
            this.RaisePropertyChanged(nameof(IsDelivered));
            this.RaisePropertyChanged(nameof(IsRead));
            this.RaisePropertyChanged(nameof(Tooltip));
        }
    }

    public bool HasStatus => Status != ChatDeliveryStatus.None;
    public bool IsDelivered => Status == ChatDeliveryStatus.Sent;
    public bool IsRead => Status == ChatDeliveryStatus.Read;

    /// <summary>A direct chat names the time it was read once that is known; groups have the readers list.</summary>
    public bool ShowsReadTime { get; set; }

    public string Tooltip => Status switch
    {
        ChatDeliveryStatus.Read when ShowsReadTime && _readers?.FirstReadAt is { } at =>
            Strings.Format("chat.receipts.readAt", ("time", ChatReceiptTime.Format(at))),
        ChatDeliveryStatus.Read => Strings.Get("chat.receipts.read"),
        ChatDeliveryStatus.Sent => Strings.Get("chat.receipts.sent"),
        _ => ""
    };

    /// <summary>Creates the readers list of this message; null where the user may not see one.</summary>
    public Func<ChatMessageReadersVM>? CreateReaders { get; set; }

    public bool CanShowReaders => CreateReaders != null && HasStatus && !message().IsDeleted;

    private ChatMessageReadersVM? _readers;

    /// <summary>The readers list, made and loaded on first use; kept up to date while the message lives.</summary>
    public ChatMessageReadersVM? Readers
    {
        get
        {
            if (_readers == null && CanShowReaders)
            {
                _readers = CreateReaders!();
                _readers.ReadersChanged += () => this.RaisePropertyChanged(nameof(Tooltip));
                _ = _readers.LoadAsync();
            }
            return _readers;
        }
    }

    /// <summary>Asks who read the message when the time of reading is about to be shown.</summary>
    public void LoadReadTime()
    {
        if (ShowsReadTime && IsRead)
            _ = Readers;
    }

    /// <summary>The message was deleted or its access changed.</summary>
    public void RefreshAccess() => this.RaisePropertyChanged(nameof(CanShowReaders));

    public void DisposeReaders()
    {
        _readers?.Dispose();
        _readers = null;
    }
}
