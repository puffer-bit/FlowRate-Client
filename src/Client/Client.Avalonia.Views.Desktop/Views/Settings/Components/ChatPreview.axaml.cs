using Avalonia.Controls;

namespace Client.Views.Settings.Components;

/// <summary>
/// A piece of a chat shown on the appearance page, so that the theme and the colors picked there can be
/// seen at once.
/// </summary>
internal sealed partial class ChatPreview : UserControl
{
    public ChatPreview()
    {
        InitializeComponent();
    }
}
