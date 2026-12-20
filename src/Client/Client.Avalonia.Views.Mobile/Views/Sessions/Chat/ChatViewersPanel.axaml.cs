using System;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Client.Mobile.Views.Sessions.Chat;

public sealed partial class ChatViewersPanel : UserControl
{
    public ChatViewersPanel() => InitializeComponent();

    public event Action? CloseRequested;

    private void OnBackClick(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
