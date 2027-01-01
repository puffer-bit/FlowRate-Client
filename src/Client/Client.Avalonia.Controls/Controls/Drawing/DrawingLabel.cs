using System;
using System.Globalization;
using Avalonia;
using Avalonia.Media;

namespace Client.Avalonia.Controls.Drawing;

/// <summary>The name of whoever put a mark or a line over the screen, drawn next to it.</summary>
internal static class DrawingLabel
{
    // Readable over a small picture too
    private const double MinFontSize = 11;

    /// <param name="radius">The size of a mark, which the text follows.</param>
    /// <param name="area">What the label stays inside of.</param>
    public static void Draw(DrawingContext context, string label, Point center, double radius, Size area)
    {
        var text = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            Typeface.Default, Math.Max(MinFontSize, radius * 0.9), Brushes.White);
        var padding = radius * 0.3;
        var size = new Size(text.Width + padding * 2, text.Height + padding);

        // Kept on the screen for the marks at its edges
        var x = Math.Clamp(center.X - size.Width / 2, 0, Math.Max(0, area.Width - size.Width));
        var y = center.Y + radius * 1.4;
        if (y + size.Height > area.Height)
            y = center.Y - radius * 1.4 - size.Height;

        context.DrawRectangle(new SolidColorBrush(Colors.Black, 0.65), null, new Rect(new Point(x, y), size),
            padding, padding);
        context.DrawText(text, new Point(x + padding, y + padding / 2));
    }
}
