using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Client.Core.Settings.Themes;

namespace Client.Application.Settings;

/// <summary>
/// A theme as text to pass to someone else: inside a <c>flowrate://theme</c> link or a theme file. The text carries
/// the whole theme, so sharing needs nothing on the server: it is just a message or a file.
/// </summary>
public static class ThemeSharing
{
    /// <summary>The extension of a theme file.</summary>
    public const string FileExtension = ".frtheme";

    // A name longer than this is cut: it is shown on a card and in a list
    public const int MaxNameLength = 64;

    // Larger texts are not themes: a theme with every token set is well below it
    private const int MaxDecodedBytes = 64 * 1024;

    private const int FormatVersion = 1;

    /// <summary>
    /// The theme as JSON of a theme file: readable, so a theme can be adjusted by hand.
    /// </summary>
    public static string ToFile(ThemeDefinition theme) =>
        JsonSerializer.Serialize(ToShared(theme), ThemeSharingJsonContext.Indented.SharedTheme);

    /// <returns>The theme, with a new id, or null when the text is not a theme.</returns>
    public static ThemeDefinition? FromFile(string json)
    {
        if (json.Length > MaxDecodedBytes)
            return null;

        try
        {
            return FromShared(JsonSerializer.Deserialize(json, ThemeSharingJsonContext.Default.SharedTheme));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The theme packed for a link: compressed JSON in base64url.
    /// </summary>
    public static string Encode(ThemeDefinition theme)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(ToShared(theme), ThemeSharingJsonContext.Default.SharedTheme);
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
            deflate.Write(json);
        return Convert.ToBase64String(output.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <returns>The theme, with a new id, or null when the text is not a packed theme.</returns>
    public static ThemeDefinition? Decode(string? data)
    {
        if (string.IsNullOrWhiteSpace(data) || data.Length > MaxDecodedBytes)
            return null;

        try
        {
            var base64 = data.Trim().Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=');
            using var input = new MemoryStream(Convert.FromBase64String(base64));
            using var deflate = new DeflateStream(input, CompressionMode.Decompress);
            using var json = new MemoryStream();
            var buffer = new byte[4096];
            int read;
            while ((read = deflate.Read(buffer)) > 0)
            {
                // A small text that unpacks into a huge one is not a theme
                if (json.Length + read > MaxDecodedBytes)
                    return null;
                json.Write(buffer, 0, read);
            }

            return FromShared(JsonSerializer.Deserialize(json.ToArray(), ThemeSharingJsonContext.Default.SharedTheme));
        }
        catch (Exception exception) when (exception is FormatException or InvalidDataException or JsonException)
        {
            return null;
        }
    }

    // Only the colors the theme sets travel: derived ones the receiver derives the same way
    private static SharedTheme ToShared(ThemeDefinition theme) => new(FormatVersion, theme.Name,
        theme.Brightness == ThemeBrightness.Light ? "light" : "dark",
        theme.Colors
            .Where(pair => ThemeColor.Parse(pair.Value) != null)
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(pair => pair.Key, pair => ThemeColor.Parse(pair.Value)!.Value.ToString()));

    private static ThemeDefinition? FromShared(SharedTheme? shared)
    {
        if (shared is not { Version: >= 1, Colors: not null })
            return null;

        // Colors that are not colors are dropped; keys this build does not know are kept for a newer one
        var colors = new Dictionary<string, string>();
        foreach (var (key, value) in shared.Colors)
        {
            if (key.Length is > 0 and <= 64 && ThemeColor.Parse(value) is { } color)
                colors[key] = color.ToString();
        }

        var name = (shared.Name ?? "").Trim();
        if (name.Length > MaxNameLength)
            name = name[..MaxNameLength];

        return new ThemeDefinition
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            Brightness = string.Equals(shared.Brightness, "light", StringComparison.OrdinalIgnoreCase)
                ? ThemeBrightness.Light
                : ThemeBrightness.Dark,
            Colors = colors
        };
    }
}

internal sealed record SharedTheme(
    [property: JsonPropertyName("v")] int Version,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("brightness")] string? Brightness,
    [property: JsonPropertyName("colors")] Dictionary<string, string>? Colors);

// Generated serializers: the app is published with NativeAOT, which has no reflection to fall back on
[JsonSerializable(typeof(SharedTheme))]
internal sealed partial class ThemeSharingJsonContext : JsonSerializerContext
{
    public static ThemeSharingJsonContext Indented { get; } = new(new JsonSerializerOptions { WriteIndented = true });
}
