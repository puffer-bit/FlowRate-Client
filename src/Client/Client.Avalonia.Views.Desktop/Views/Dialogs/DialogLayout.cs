using System;
using Avalonia;
using Avalonia.Controls;

namespace Client.Views.Dialogs;

/// <summary>Fixed header and footer around a scrollable dialog body; rows 1 and 3 hold separators.</summary>
/// <remarks>
/// The scroll bar of the body takes a column of its own at the right edge of the card, which would add its width to
/// the right margin of the content only. While the bar is shown the content gives that width back, so the content
/// stands as far from the right edge (past the bar) as from the left one.
/// </remarks>
public sealed class DialogLayout : Grid
{
    // The column of the vertical bar: its width and the gap before it (ScrollViewerTheme, ScrollBarTheme)
    private const double BarSpace = 16;

    // Between the bar and the edge of the card
    private const double BarInset = 4;

    public DialogLayout() => RowDefinitions = RowDefinitions.Parse("Auto,1,*,1,Auto");

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        foreach (var child in Children)
            if (child is ScrollViewer scroll && GetRow(scroll) == 2)
                BodyScroll.Attach(scroll);
    }

    private sealed class BodyScroll
    {
        private readonly ScrollViewer _scroll;
        private Control? _content;
        private Thickness _margin;
        private bool? _isShown;

        private BodyScroll(ScrollViewer scroll) => _scroll = scroll;

        public static void Attach(ScrollViewer scroll)
        {
            if (scroll.Tag is BodyScroll)
                return;

            var body = new BodyScroll(scroll);
            scroll.Tag = body;
            scroll.PropertyChanged += (_, e) =>
            {
                if (e.Property == ScrollViewer.ExtentProperty || e.Property == ScrollViewer.ViewportProperty
                    || e.Property == ContentControl.ContentProperty)
                    body.Update();
            };
            body.Update();
        }

        private void Update()
        {
            if (!ReferenceEquals(_content, _scroll.Content))
            {
                if (_content != null && _isShown == true)
                    _content.Margin = _margin;
                _content = _scroll.Content as Control;
                _margin = _content?.Margin ?? default;
                _isShown = null;
            }
            if (_content == null)
                return;

            var isShown = _scroll.VerticalScrollBarVisibility != global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
                          // Once shown the bar stays until the content is clearly shorter: the wider content reflows
                          // shorter, and hiding the bar at once would make it narrower and longer again
                          && _scroll.Extent.Height > _scroll.Viewport.Height + (_isShown == true ? -24 : 0.5);
            if (isShown == _isShown)
                return;

            _isShown = isShown;
            _scroll.Margin = isShown ? new Thickness(0, 0, BarInset, 0) : default;
            _content.Margin = isShown
                ? new Thickness(_margin.Left, _margin.Top, Math.Max(0, _margin.Right - BarSpace - BarInset), _margin.Bottom)
                : _margin;
        }
    }
}
