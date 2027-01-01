using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Client.Avalonia.Controls.Drawing;
using Client.Avalonia.Localization;

namespace Client.Views.Overlay;

/// <summary>What of the overlay can be clicked, over the darkened game.</summary>
internal sealed partial class InteractiveOverlayView : UserControl
{
    private bool _isSliding;

    public InteractiveOverlayView()
    {
        InitializeComponent();
        ScaleSlider.ValueChanged += (_, _) =>
        {
            // The slider would run away from the pointer that holds it
            if (!_isSliding)
                ApplyToolbarScale();
            Cards.Scale = ScaleSlider.Value;
            ScaleChanged?.Invoke(ScaleSlider.Value);
        };
        // The slider handles the pointer itself
        ScaleSlider.AddHandler(PointerPressedEvent, (_, _) => _isSliding = true, RoutingStrategies.Tunnel);
        ScaleSlider.AddHandler(PointerCaptureLostEvent, (_, _) =>
        {
            _isSliding = false;
            ApplyToolbarScale();
        }, RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>The user is done with the overlay.</summary>
    public event Action? Left;

    public event Action<double>? ScaleChanged;

    public void Fill(OverlaySession session, OverlayLook look)
    {
        CallBar.DataContext = session.Bar;
        MembersList.ItemsSource = session.Members;
        MembersCard.PlaceIn(look.MembersCorner);
        Notices.Notices = session.Notices;
        Notices.Corner = look.NoticesCorner;
        HintText.Text = look.Keys == null ? "Esc" : Strings.Format("overlay.keys", ("keys", look.Keys));
        ScaleSlider.Value = look.Scale;
        ApplyToolbarScale();
        Cards.Scale = look.Scale;
    }

    public void Take(ViewerDrawings drawings) => Drawings.Children.Add(drawings);

    private void ApplyToolbarScale() => Toolbar.Scale = ScaleSlider.Value;

    private void OnBackClick(object? sender, RoutedEventArgs e) => Left?.Invoke();
}
