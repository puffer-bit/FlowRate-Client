using Avalonia.Layout;
using Client.Core.Settings;

namespace Client.Views.Overlay;

internal static class OverlayCorners
{
    public static bool IsRight(this OverlayCorner corner) => corner is OverlayCorner.TopRight or OverlayCorner.BottomRight;

    public static bool IsBottom(this OverlayCorner corner) => corner is OverlayCorner.BottomLeft or OverlayCorner.BottomRight;

    /// <summary>Puts a control in the corner of what it lies in.</summary>
    public static void PlaceIn(this Layoutable control, OverlayCorner corner)
    {
        control.HorizontalAlignment = corner.IsRight() ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        control.VerticalAlignment = corner.IsBottom() ? VerticalAlignment.Bottom : VerticalAlignment.Top;
    }
}
