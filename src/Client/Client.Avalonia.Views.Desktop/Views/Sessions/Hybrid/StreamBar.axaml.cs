using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace Client.Views.Sessions.Hybrid;

/// <summary>
/// The bar over the picture of one stream, the same on its tile and in its windows: what is shown and by whom,
/// who watches it, and where the picture can go. What only one place can do goes into <see cref="Actions"/>.
/// While the list of viewers is open the bar has the class <c>audienceOpen</c>, so that it stays.
/// </summary>
public sealed partial class StreamBar : UserControl
{
    public static readonly StyledProperty<object?> ActionsProperty =
        AvaloniaProperty.Register<StreamBar, object?>(nameof(Actions));

    public StreamBar()
    {
        InitializeComponent();

        if (ViewersButton.Content is Button { Flyout: PopupFlyoutBase flyout })
        {
            flyout.Opening += (_, _) => Classes.Set("audienceOpen", true);
            flyout.Closed += (_, _) => Classes.Set("audienceOpen", false);
        }
    }

    /// <summary>The buttons at the end of the bar that belong to the place showing it.</summary>
    public object? Actions
    {
        get => GetValue(ActionsProperty);
        set => SetValue(ActionsProperty, value);
    }
}
