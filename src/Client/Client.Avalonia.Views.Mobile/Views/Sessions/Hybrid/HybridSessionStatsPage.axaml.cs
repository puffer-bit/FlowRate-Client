using System;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Client.Mobile.Views.Sessions.Hybrid;

public sealed partial class HybridSessionStatsPage : UserControl
{
    public event Action? CloseRequested;

    public HybridSessionStatsPage()
    {
        InitializeComponent();
    }

    private void OnBackClick(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
