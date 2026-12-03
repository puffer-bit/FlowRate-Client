using System.Diagnostics.CodeAnalysis;
using Avalonia.Media;
using Avalonia.Media.Fonts;

namespace Client.Avalonia.Icons;

public static class EmojiFont
{
    /// <summary>
    /// The platform-compatible color emoji font used throughout the application; registered by
    /// <see cref="AppFonts.WithAppFonts"/>.
    /// </summary>
    public static readonly FontFamily Family = new(Collection.Address + "#Noto Color Emoji");

    // The Windows font backend can resolve COLRv1 glyphs without rendering their color layers,
    // leaving blank space instead of falling back. Bundle Noto's CBDT/CBLC build for Windows.
    private static readonly Uri Source = new(OperatingSystem.IsWindows()
        ? "avares://Client.Avalonia.Assets/Fonts/EmojiWindows"
        : "avares://Client.Avalonia.Assets/Fonts/Emoji");

    /// <summary>
    /// Color emoji have no bold or italic form. Avalonia would load one more copy of the whole font for every
    /// bold or italic use, so this collection answers all of them with the one face.
    /// </summary>
    internal sealed class Collection : FontCollectionBase
    {
        public const string Address = "fonts:FlowRateEmoji";

        private readonly Lazy<bool> _loaded;

        public Collection() => _loaded = new Lazy<bool>(() => TryAddFontSource(Source));

        public override Uri Key { get; } = new(Address);

        public override bool TryGetGlyphTypeface(string familyName, FontStyle style, FontWeight weight, FontStretch stretch,
            [NotNullWhen(true)] out GlyphTypeface? glyphTypeface)
        {
            glyphTypeface = null;
            return _loaded.Value && base.TryGetGlyphTypeface(familyName, style, weight, stretch, out glyphTypeface);
        }

        public override bool TryCreateSyntheticGlyphTypeface(GlyphTypeface glyphTypeface, FontStyle style, FontWeight weight,
            FontStretch stretch, [NotNullWhen(true)] out GlyphTypeface? syntheticGlyphTypeface)
        {
            syntheticGlyphTypeface = null;
            return false;
        }
    }
}
