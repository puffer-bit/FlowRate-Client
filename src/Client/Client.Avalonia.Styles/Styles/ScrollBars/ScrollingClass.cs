using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Client.Avalonia.Styles.ScrollBars;

/// <summary>
/// Marks every scroll viewer with the "scrolling" class while its content moves and for a second after it
/// stops. A touch screen has no hover, so this is what shows the scroll bars there.
/// </summary>
public static class ScrollingClass
{
    private const string ClassName = "scrolling";
    private static readonly TimeSpan HideDelay = TimeSpan.FromSeconds(1);
    private static readonly ConditionalWeakTable<ScrollViewer, DispatcherTimer> Timers = new();
    private static bool _installed;

    /// <summary>
    /// Whether the scroll viewer shows its bars while the pointer is over it. True on pointer platforms;
    /// <see cref="Install"/> turns it off, since a touch screen has no hover and shows them while scrolling.
    /// </summary>
    // Hosted on Control rather than ScrollViewer: registering on ScrollViewer gives it metadata there already,
    // and Install's override for ScrollViewer would then throw
    public static readonly AttachedProperty<bool> RevealOnHoverProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("RevealOnHover", typeof(ScrollingClass), true);

    public static bool GetRevealOnHover(ScrollViewer viewer) => viewer.GetValue(RevealOnHoverProperty);
    public static void SetRevealOnHover(ScrollViewer viewer, bool value) => viewer.SetValue(RevealOnHoverProperty, value);

    /// <summary>Starts watching all scroll viewers of the application. Call once, on the UI thread.</summary>
    public static void Install()
    {
        if (_installed)
            return;
        _installed = true;
        RevealOnHoverProperty.OverrideDefaultValue<ScrollViewer>(false);
        ScrollViewer.ScrollChangedEvent.AddClassHandler<ScrollViewer>(OnScrollChanged);
    }

    private static void OnScrollChanged(ScrollViewer viewer, ScrollChangedEventArgs e)
    {
        // A change of the extent or the viewport alone (content loaded, window resized) is not scrolling
        if (e.OffsetDelta.X == 0 && e.OffsetDelta.Y == 0)
            return;

        viewer.Classes.Add(ClassName);
        var timer = Timers.GetValue(viewer, CreateTimer);
        timer.Stop();
        timer.Start();
    }

    private static DispatcherTimer CreateTimer(ScrollViewer viewer)
    {
        var weak = new WeakReference<ScrollViewer>(viewer);
        var timer = new DispatcherTimer { Interval = HideDelay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (weak.TryGetTarget(out var target))
                target.Classes.Remove(ClassName);
        };
        return timer;
    }
}
