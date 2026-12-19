using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace Client.Avalonia.Video;

/// <summary>
/// Makes a rectangle of the window fully transparent, so that a picture the platform draws under the window
/// shows through it. Whatever is drawn after it, such as menus and the buttons of a tile, stays over the picture.
/// </summary>
internal sealed class SurfaceHole(Rect bounds) : ICustomDrawOperation
{
    public Rect Bounds { get; } = bounds;

    public bool HitTest(Point p) => false;

    public bool Equals(ICustomDrawOperation? other) => other is SurfaceHole hole && hole.Bounds == Bounds;

    public void Render(ImmediateDrawingContext context)
    {
        if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature feature)
            return;

        using var lease = feature.Lease();
        using var paint = new SKPaint { BlendMode = SKBlendMode.Clear };
        lease.SkCanvas.DrawRect(Bounds.ToSKRect(), paint);
    }

    public void Dispose()
    {
    }
}

/// <summary>
/// Clears its <see cref="Area"/>, in its own coordinates, with a <see cref="SurfaceHole"/>; draws nothing while it is null.
/// </summary>
internal sealed class SurfaceHoleView : Control
{
    private Rect? _area;

    public SurfaceHoleView() => IsHitTestVisible = false;

    public Rect? Area
    {
        get => _area;
        set
        {
            if (_area == value)
                return;

            _area = value;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        if (_area is { } area)
            context.Custom(new SurfaceHole(area));
    }
}
