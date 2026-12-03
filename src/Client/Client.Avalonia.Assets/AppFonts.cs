using System.Collections;
using Avalonia;
using Avalonia.Media;

namespace Client.Avalonia.Icons;

/// <summary>Bundled text and emoji fonts, independent of the fonts installed on the device.</summary>
public static class AppFonts
{
    private const string Latin = "avares://Client.Avalonia.Assets/Fonts/NotoSans#Noto Sans";
    private const string Japanese = "avares://Client.Avalonia.Assets/Fonts/NotoSansJP#Noto Sans JP";
    private const string Chinese = "avares://Client.Avalonia.Assets/Fonts/NotoSansSC#Noto Sans SC";

    // Chinese and Japanese characters only: Avalonia copies every face of a family it looks into to native
    // memory (33 MB for the two) and keeps them, so an arrow or a symbol must not reach these fonts.
    private static readonly UnicodeRange CjkRange = new(
    [
        new(0x2E80, 0x2FFF),   // radicals
        new(0x3000, 0x312F),   // punctuation, kana, bopomofo
        new(0x3190, 0x33FF),   // kanbun, strokes, enclosed and squared characters
        new(0x3400, 0x4DBF),   // ideographs, extension A
        new(0x4E00, 0x9FFF),   // ideographs
        new(0xF900, 0xFAFF),   // compatibility ideographs
        new(0xFE10, 0xFE1F),   // vertical forms
        new(0xFE30, 0xFE4F),   // compatibility forms
        new(0xFF00, 0xFFEF),   // half-width and full-width forms
        new(0x1AFF0, 0x1B16F), // kana supplement
        new(0x1F200, 0x1F2FF), // enclosed ideographs
        new(0x20000, 0x3FFFF)  // ideographs of the supplementary planes
    ]);

    private static readonly FontFallback Emoji = new() { FontFamily = EmojiFont.Family };
    private static readonly FontFallback ChineseOnly = new() { FontFamily = new FontFamily(Chinese), UnicodeRange = CjkRange };
    private static readonly FontFallback JapaneseOnly = new() { FontFamily = new FontFamily(Japanese), UnicodeRange = CjkRange };

    private static readonly FontFamily Default = new(Latin);
    // Not the default family: a change of the family is what makes the text on screen be laid out again
    private static readonly FontFamily JapaneseText = new(Latin + ", " + Japanese);

    private static readonly OrderedFallbacks Fallbacks = new([Emoji, ChineseOnly, JapaneseOnly]);

    /// <summary>
    /// Shared Han characters have regional forms: puts the font of the language first and returns the family of
    /// the application's text.
    /// </summary>
    public static FontFamily UseLanguage(string? language)
    {
        var japanese = language?.StartsWith("ja", StringComparison.OrdinalIgnoreCase) == true;
        Fallbacks.Items = japanese ? [Emoji, JapaneseOnly, ChineseOnly] : [Emoji, ChineseOnly, JapaneseOnly];
        return japanese ? JapaneseText : Default;
    }

    public static AppBuilder WithAppFonts(this AppBuilder builder) =>
        builder.With(new FontManagerOptions
        {
            DefaultFamilyName = Latin,
            FontFallbacks = Fallbacks
        }).ConfigureFonts(fonts => fonts.AddFontCollection(new EmojiFont.Collection()));

    // The font manager keeps the list it was given and reads it on every lookup
    private sealed class OrderedFallbacks(FontFallback[] items) : IReadOnlyList<FontFallback>
    {
        private volatile FontFallback[] _items = items;

        public FontFallback[] Items { set => _items = value; }

        public int Count => _items.Length;

        public FontFallback this[int index] => _items[index];

        public IEnumerator<FontFallback> GetEnumerator() => ((IEnumerable<FontFallback>)_items).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
