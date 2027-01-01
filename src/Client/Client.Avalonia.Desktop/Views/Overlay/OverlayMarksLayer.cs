using System;
using System.Collections.Generic;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace Client.Views.Overlay;

/// <summary>
/// Draws marks that fade away by themselves. Knows neither where they come from nor what they point at. UI thread.
/// </summary>
internal sealed class OverlayMarksLayer : Control
{
    private const double RadiusShare = 0.018;
    private const double FadeShare = 0.25;
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(2.5);
    private static readonly TimeSpan RingPeriod = TimeSpan.FromSeconds(0.8);

    private readonly List<Mark> _marks = [];
    private bool _isFrameRequested;

    public bool IsEmpty => _marks.Count == 0;

    /// <summary>The last mark has faded away, so there is nothing left to show.</summary>
    public event Action? Emptied;

    public OverlayMarksLayer()
    {
        IsHitTestVisible = false;
    }

    /// <param name="point">Where on the layer, from 0 to 1 in both directions.</param>
    /// <param name="authorId">Who put it, for <see cref="RemoveAuthor"/>.</param>
    public void Add(Point point, Color color, string? label, int? authorId = null)
    {
        _marks.Add(new Mark(point, color, label, authorId, Stopwatch.GetTimestamp()));
        InvalidateVisual();
        RequestFrame();
    }

    /// <summary>Takes away the marks of one person.</summary>
    public void RemoveAuthor(int authorId)
    {
        if (_marks.RemoveAll(mark => mark.AuthorId == authorId) == 0)
            return;

        InvalidateVisual();
        if (_marks.Count == 0)
            Emptied?.Invoke();
    }

    public void Clear()
    {
        if (_marks.Count == 0)
            return;

        _marks.Clear();
        InvalidateVisual();
        Emptied?.Invoke();
    }

    public override void Render(DrawingContext context)
    {
        // Not laid out yet
        if (Bounds.Height <= 0)
            return;

        // By the height of the screen, so that a mark looks the same on any of them
        var radius = Bounds.Height * RadiusShare;

        foreach (var mark in _marks)
        {
            var age = Stopwatch.GetElapsedTime(mark.ShownAt);
            var left = 1 - age / Lifetime;

            if (left <= 0)
                continue;

            using (context.PushOpacity(Math.Min(1, left / FadeShare)))
                Draw(context, mark, age, radius);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        RequestFrame();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        // The frame of the old window may never come
        _isFrameRequested = false;
    }

    private void Draw(DrawingContext context, Mark mark, TimeSpan age, double radius)
    {
        var center = new Point(mark.Point.X * Bounds.Width, mark.Point.Y * Bounds.Height);
        var brush = new SolidColorBrush(mark.Color);
        var ring = age / RingPeriod % 1;

        // The dark outline keeps the mark readable over a bright picture
        using (context.PushOpacity(1 - ring))
        {
            var ringRadius = radius * (1 + ring * 1.5);
            context.DrawEllipse(null, new Pen(Brushes.Black, radius * 0.3), center, ringRadius, ringRadius);
            context.DrawEllipse(null, new Pen(brush, radius * 0.16), center, ringRadius, ringRadius);
        }

        context.DrawEllipse(brush, new Pen(Brushes.Black, radius * 0.1), center, radius * 0.4, radius * 0.4);

        if (!string.IsNullOrEmpty(mark.Label))
            OverlayLabel.Draw(context, mark.Label, center, radius, Bounds.Size);
    }

    private void RequestFrame()
    {
        if (_isFrameRequested || _marks.Count == 0 || TopLevel.GetTopLevel(this) is not { } topLevel)
            return;

        _isFrameRequested = true;
        topLevel.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan time)
    {
        if (!_isFrameRequested)
            return;

        _isFrameRequested = false;

        if (_marks.Count == 0)
            return;

        _marks.RemoveAll(mark => Stopwatch.GetElapsedTime(mark.ShownAt) >= Lifetime);
        InvalidateVisual();

        if (_marks.Count == 0)
            // Not from inside the frame: whoever listens hides the window
            Dispatcher.UIThread.Post(() =>
            {
                if (_marks.Count == 0)
                    Emptied?.Invoke();
            });
        else
            RequestFrame();
    }

    private sealed record Mark(Point Point, Color Color, string? Label, int? AuthorId, long ShownAt);
}
