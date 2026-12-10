using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Client.ViewModels.Sessions.List;

/// <summary>
/// One of the colors the zone of a category can be given.
/// </summary>
/// <param name="Key">The name it is saved by.</param>
public sealed record CategoryColor(string Key, IBrush Brush, IBrush ZoneBrush)
{
    // Faint enough for the text of the rows to stay readable in light and dark themes
    private const byte ZoneAlpha = 0x2E;

    public static IReadOnlyList<CategoryColor> All { get; } =
    [
        Create("red", 0xE5484D),
        Create("orange", 0xF76B15),
        Create("yellow", 0xE2B203),
        Create("green", 0x30A46C),
        Create("teal", 0x12A5B8),
        Create("blue", 0x3E7BFA),
        Create("purple", 0x8E4EC6),
        Create("pink", 0xD6409F)
    ];

    public static CategoryColor? Find(string? key) => All.FirstOrDefault(color => color.Key == key);

    private static CategoryColor Create(string key, uint rgb)
    {
        var color = Color.FromUInt32(0xFF000000 | rgb);
        return new CategoryColor(key, new ImmutableSolidColorBrush(color),
            new ImmutableSolidColorBrush(new Color(ZoneAlpha, color.R, color.G, color.B)));
    }
}
