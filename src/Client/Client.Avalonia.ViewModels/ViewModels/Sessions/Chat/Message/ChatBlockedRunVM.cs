using System;
using Client.Avalonia.Localization;
using ReactiveUI;

namespace Client.ViewModels.Sessions.Chat;

/// <summary>
/// The line that stands for consecutive messages of blocked users: how many there are, and a click that shows
/// or hides them. The timeline keeps it while at least one of its messages is loaded.
/// </summary>
public sealed class ChatBlockedRunVM(Action toggled) : ReactiveObject, IMessageListItemVM
{
    public int Count
    {
        get;
        internal set
        {
            if (field == value)
                return;
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(Text));
        }
    }

    /// <summary>The messages are shown under the line.</summary>
    public bool IsExpanded
    {
        get;
        internal set
        {
            if (field == value)
                return;
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(ActionText));
        }
    }

    public string Text => Strings.Format("chat.blocked.messages", ("count", Count));

    public string ActionText => Strings.Get(IsExpanded ? "chat.blocked.hide" : "chat.blocked.show");

    public void Toggle()
    {
        IsExpanded = !IsExpanded;
        toggled();
    }

    public void UpdateTexts()
    {
        this.RaisePropertyChanged(nameof(Text));
        this.RaisePropertyChanged(nameof(ActionText));
    }
}
