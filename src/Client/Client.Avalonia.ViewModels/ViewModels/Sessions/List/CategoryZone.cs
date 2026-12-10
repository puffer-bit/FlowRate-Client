using Avalonia;
using Avalonia.Media;

namespace Client.ViewModels.Sessions.List;

/// <summary>
/// How a row is drawn as a part of the zone of its category. The rows of one zone touch each
/// other, with the usual gap between them moved inside, so a zone changes no heights.
/// A zone without a color is shaped the same, so that choosing or dropping a color only fades it.
/// </summary>
public sealed record CategoryZone(IBrush Background, CornerRadius Corners, Thickness Margin, Thickness Padding)
{
    private const double Radius = 8;
    private const double Gap = 2;

    /// <summary>A row outside any category, laid out as any row of a list.</summary>
    public static CategoryZone None { get; } = new(Brushes.Transparent, new CornerRadius(Radius),
        new Thickness(0, Gap), default);

    public static CategoryZone Of(CategoryColor? color, bool isTop, bool isBottom)
    {
        var top = isTop ? Radius : 0;
        var bottom = isBottom ? Radius : 0;
        return new CategoryZone(color?.ZoneBrush ?? Brushes.Transparent, new CornerRadius(top, top, bottom, bottom),
            new Thickness(0, isTop ? Gap : 0, 0, isBottom ? Gap : 0), new Thickness(0, Gap));
    }
}
