using System;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Rendering.Composition;
using Avalonia.Skia;
using SkiaSharp;

namespace Client.Avalonia.Controls.LoadingIndicators;

/// <summary>
/// Draws a <see cref="ProgressRing"/> on the render thread of the compositor. The ring only tells it what to draw
/// when that changes; an indeterminate one is turned here frame by frame, so it keeps turning while the UI thread
/// is busy and costs the UI thread nothing while it turns.
/// </summary>
internal sealed class ProgressRingRenderer : CompositionCustomVisualHandler
{
    // As the style animation of the ring had it: the arc goes around in 2 s and grows from 36° to 140° and back,
    // each way in 1 s
    private const double TurnSeconds = 2;
    private const double BreathSeconds = 1;
    private const double ShortestSweep = 36;
    private const double LongestSweep = 140;

    // What a ring looks like now; sent by the ring on the UI thread
    internal readonly record struct State(
        Color? Track,
        Color? Fill,
        double Thickness,
        bool PreserveAspect,
        bool IsSpinning,
        double StartAngle,
        double SweepAngle);

    private State _state;
    private bool _isFrameRequested;

    public override void OnMessage(object message)
    {
        if (message is not State state)
            return;

        _state = state;
        Invalidate();
        RequestFrame();
    }

    private void RequestFrame()
    {
        if (!_state.IsSpinning || _isFrameRequested)
            return;

        _isFrameRequested = true;
        RegisterForNextAnimationFrameUpdate();
    }

    public override void OnAnimationFrameUpdate()
    {
        _isFrameRequested = false;

        if (!_state.IsSpinning)
            return;

        Invalidate();
        RequestFrame();
    }

    public override void OnRender(ImmediateDrawingContext context)
    {
        var state = _state;
        var thickness = Math.Max(0, state.Thickness);
        var size = EffectiveSize;

        // The stroke lies inside the bounds, as the ellipse and the arc of a shape have it
        var oval = state.PreserveAspect
            ? Square(size.X, size.Y)
            : new Rect(0, 0, size.X, size.Y);
        oval = oval.Deflate(thickness / 2);

        if (oval.Width <= 0 || oval.Height <= 0 || thickness <= 0)
            return;

        var (start, sweep) = state.IsSpinning ? Spin(CompositionNow) : (state.StartAngle, state.SweepAngle);

        if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is ISkiaSharpApiLeaseFeature feature)
        {
            using var lease = feature.Lease();
            DrawWithSkia(lease.SkCanvas, state, oval, thickness, start, sweep);
        }
        else
        {
            DrawWithLines(context, state, oval, thickness, start, sweep);
        }
    }

    private static Rect Square(double width, double height)
    {
        var side = Math.Min(width, height);
        return new Rect((width - side) / 2, (height - side) / 2, side, side);
    }

    // Degrees from 3 o'clock, clockwise, as the Arc shape counts them
    private static (double Start, double Sweep) Spin(TimeSpan now)
    {
        var seconds = now.TotalSeconds;
        var start = -90 + 360 * (seconds % TurnSeconds / TurnSeconds);

        // Forth and back, eased both ways
        var phase = seconds % (2 * BreathSeconds) / BreathSeconds;
        var progress = phase <= 1 ? phase : 2 - phase;
        var eased = -(Math.Cos(Math.PI * progress) - 1) / 2;

        return (start, ShortestSweep + (LongestSweep - ShortestSweep) * eased);
    }

    private static void DrawWithSkia(SKCanvas canvas, State state, Rect oval, double thickness, double start,
        double sweep)
    {
        var rect = new SKRect((float)oval.Left, (float)oval.Top, (float)oval.Right, (float)oval.Bottom);
        using var paint = new SKPaint();
        paint.IsAntialias = true;
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = (float)thickness;
        paint.StrokeCap = SKStrokeCap.Round;

        if (state.Track is { } track)
        {
            paint.Color = new SKColor(track.R, track.G, track.B, track.A);
            canvas.DrawOval(rect, paint);
        }

        if (state.Fill is not { } fill || sweep == 0)
            return;

        paint.Color = new SKColor(fill.R, fill.G, fill.B, fill.A);
        if (Math.Abs(sweep) >= 360)
            canvas.DrawOval(rect, paint);
        else
            canvas.DrawArc(rect, (float)start, (float)sweep, false, paint);
    }

    // Without Skia: the arc as short lines with round ends
    private static void DrawWithLines(ImmediateDrawingContext context, State state, Rect oval, double thickness,
        double start, double sweep)
    {
        var center = oval.Center;
        var radiusX = oval.Width / 2;
        var radiusY = oval.Height / 2;

        if (state.Track is { } track)
            context.DrawEllipse(null, new ImmutablePen(new ImmutableSolidColorBrush(track), thickness), center,
                radiusX, radiusY);

        if (state.Fill is not { } fill || sweep == 0)
            return;

        sweep = Math.Clamp(sweep, -360, 360);
        var pen = new ImmutablePen(new ImmutableSolidColorBrush(fill), thickness, lineCap: PenLineCap.Round);
        var steps = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / 6));
        var previous = PointAt(center, radiusX, radiusY, start);

        for (var i = 1; i <= steps; i++)
        {
            var next = PointAt(center, radiusX, radiusY, start + sweep * i / steps);
            context.DrawLine(pen, previous, next);
            previous = next;
        }
    }

    private static Point PointAt(Point center, double radiusX, double radiusY, double degrees)
    {
        var radians = degrees * Math.PI / 180;
        return new Point(center.X + radiusX * Math.Cos(radians), center.Y + radiusY * Math.Sin(radians));
    }
}
