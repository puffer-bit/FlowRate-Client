using Avalonia.Controls;
using Avalonia.Interactivity;
using Client.ViewModels.Sessions.Hybrid;

namespace Client.Views.Sessions.Hybrid;

/// <summary>The name of the session and the state of its connection, which opens its statistics</summary>
public sealed partial class HybridSessionHeader : UserControl
{
    private void OnSessionLogs(object? sender, RoutedEventArgs e)
    {
        if (DataContext is HybridSessionStatusBarVM session)
            HybridSessionLogsView.Open(this, session);
    }

    public HybridSessionHeader()
    {
        InitializeComponent();
    }
}
