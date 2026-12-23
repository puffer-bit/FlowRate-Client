using Avalonia.Controls;
using Avalonia.Interactivity;
using Client.Views.Sessions.Hybrid;

namespace Client.Views.Main;

/// <summary>
/// The hybrid session the user is in, shown in the side panel of the main window while other content
/// is open.
/// </summary>
internal sealed partial class HybridSessionPanel : UserControl
{
    private void OnSessionLogs(object? sender, RoutedEventArgs e)
    {
        if (sender is HybridSessionStatsCard { Session: { } session })
            HybridSessionLogsView.Open(this, session);
    }

    public HybridSessionPanel()
    {
        InitializeComponent();
    }
}
