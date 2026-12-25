using System;
using Avalonia.Controls;
using Avalonia.Input;
using Client.Views.Shared.Chat;

namespace Client.Mobile.Views.Sessions.Chat;

/// <summary>
/// The whole list of who read a message or who reacted to it, opened from its island in the message menu.
/// </summary>
public sealed partial class ChatMessageDetailsPanel : UserControl
{
    public ChatMessageDetailsPanel()
    {
        InitializeComponent();
        ReadersPanel.BackRequested += () => CloseRequested?.Invoke();
        ReactionsPanel.BackRequested += () => CloseRequested?.Invoke();
        ShowsReactions = false;
    }

    public event Action? CloseRequested;

    /// <summary>Shows who reacted rather than who read the message.</summary>
    public bool ShowsReactions
    {
        get => ReactionsPanel.IsVisible;
        set
        {
            ReadersPanel.IsVisible = !value;
            ReactionsPanel.IsVisible = value;
        }
    }

    // The menu of the user; what is picked in it leaves the chat or acts on it, so the page goes away
    private void OnUserPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is Control row)
            ChatUserMenu.OpenForReader(row, e, () => CloseRequested?.Invoke());
    }
}
