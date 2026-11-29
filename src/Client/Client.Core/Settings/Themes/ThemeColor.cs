using System.Globalization;

namespace Client.Core.Settings.Themes;

/// <summary>
/// An opaque color of a theme. Colors of a theme are stored as "#RRGGBB"; the transparency some of them are drawn
/// with is decided where they are drawn, so a user picks only the color.
/// </summary>
public readonly record struct ThemeColor(byte R, byte G, byte B)
{
    public static readonly ThemeColor White = new(255, 255, 255);
    public static readonly ThemeColor Black = new(0, 0, 0);

    /// <summary>
    /// Reads "#RRGGBB", "#AARRGGBB" or "#RGB"; the transparency of "#AARRGGBB" is dropped.
    /// </summary>
    /// <returns>null for a value that is not a color.</returns>
    public static ThemeColor? Parse(string? value)
    {
        if (value is not { Length: > 1 } || value[0] != '#')
            return null;

        var hex = value.AsSpan(1);
        if (!uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var number))
            return null;

        return hex.Length switch
        {
            3 => new ThemeColor((byte)((number >> 8 & 0xF) * 17), (byte)((number >> 4 & 0xF) * 17),
                (byte)((number & 0xF) * 17)),
            6 or 8 => new ThemeColor((byte)(number >> 16), (byte)(number >> 8), (byte)number),
            _ => null
        };
    }

    /// <summary>
    /// A share of <paramref name="other"/> blended into this color: 0 keeps it, 1 gives the other one.
    /// </summary>
    public ThemeColor Mix(ThemeColor other, double share) =>
        new(MixChannel(R, other.R, share), MixChannel(G, other.G, share), MixChannel(B, other.B, share));

    /// <summary>
    /// How bright the color looks, from 0 for black to 1 for white (relative luminance of sRGB).
    /// </summary>
    public double Luminance => 0.2126 * Linear(R) + 0.7152 * Linear(G) + 0.0722 * Linear(B);

    public override string ToString() => $"#{R:X2}{G:X2}{B:X2}";

    private static byte MixChannel(byte channel, byte other, double share) =>
        (byte)Math.Round(channel + (other - channel) * Math.Clamp(share, 0, 1));

    private static double Linear(byte channel)
    {
        var value = channel / 255.0;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }
}
