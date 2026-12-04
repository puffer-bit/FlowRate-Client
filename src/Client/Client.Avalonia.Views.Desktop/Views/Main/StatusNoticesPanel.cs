using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;

namespace Client.Views.Main;

/// <summary>
/// Lays the notices of the status bar in a row, each at its full size: none is squeezed. The last child is the
/// "…" button. While all the notices fit, it is left out; else the notices that fit come first, then the button,
/// and the rest are left out of the row for its menu (<see cref="Overflowed"/>).
/// </summary>
internal sealed class StatusNoticesPanel : Panel
{
    private readonly List<Control> _shown = [];
    private readonly List<Control> _overflowed = [];

    public StatusNoticesPanel()
    {
        // What is left out is laid past the edge, where nothing of it is seen or clicked
        ClipToBounds = true;
    }

    /// <summary>The notices that did not fit, in their order, as the last layout found.</summary>
    public IReadOnlyList<Control> Overflowed => _overflowed;

    private Control? MoreButton => Children.Count > 0 ? Children[^1] : null;

    protected override Size MeasureOverride(Size availableSize)
    {
        var unbounded = new Size(double.PositiveInfinity, availableSize.Height);
        foreach (var child in Children)
            child.Measure(unbounded);

        _shown.Clear();
        _overflowed.Clear();

        var notices = Children.Take(Math.Max(0, Children.Count - 1)).Where(child => child.IsVisible).ToList();
        var height = Children.Where(child => child.IsVisible).Select(child => child.DesiredSize.Height)
            .DefaultIfEmpty(0).Max();
        var total = notices.Sum(child => child.DesiredSize.Width);

        if (total <= availableSize.Width)
        {
            _shown.AddRange(notices);
            return new Size(total, height);
        }

        // Room is kept for the button whatever fits before it
        var room = availableSize.Width - (MoreButton?.DesiredSize.Width ?? 0);
        var used = 0.0;
        foreach (var notice in notices)
        {
            if (_overflowed.Count == 0 && used + notice.DesiredSize.Width <= room)
            {
                _shown.Add(notice);
                used += notice.DesiredSize.Width;
            }
            else
            {
                _overflowed.Add(notice);
            }
        }

        var width = used + (MoreButton?.DesiredSize.Width ?? 0);
        return new Size(Math.Min(width, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var x = 0.0;
        foreach (var notice in _shown)
        {
            notice.Arrange(new Rect(x, 0, notice.DesiredSize.Width, finalSize.Height));
            x += notice.DesiredSize.Width;
        }

        if (MoreButton is { } more)
        {
            if (_overflowed.Count > 0)
            {
                more.Arrange(new Rect(x, 0, more.DesiredSize.Width, finalSize.Height));
            }
            else
            {
                Hide(more);
            }
        }

        foreach (var notice in _overflowed)
            Hide(notice);

        return finalSize;

        void Hide(Control child) =>
            child.Arrange(new Rect(finalSize.Width + 1, 0, child.DesiredSize.Width, finalSize.Height));
    }
}
