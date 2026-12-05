namespace Client.Core.Settings.Themes;

/// <summary>
/// Turns a theme into every color it has: the ones it sets, the base ones of the built-in theme of its brightness
/// for the rest, and the derived ones that follow from those.
/// </summary>
public static class ThemeResolver
{
    public static IReadOnlyDictionary<string, ThemeColor> Resolve(ThemeDefinition theme)
    {
        var fallback = ThemePresets.For(theme.Brightness);
        var resolved = new Dictionary<string, ThemeColor>(ThemeTokens.All.Count);

        ThemeColor Get(ThemeToken token)
        {
            if (resolved.TryGetValue(token.Key, out var known))
                return known;

            var color = ThemeColor.Parse(theme.Colors.GetValueOrDefault(token.Key))
                ?? (token.Derive is { } derive
                    ? derive(Get, theme.Brightness)
                    : ThemeColor.Parse(fallback.Colors.GetValueOrDefault(token.Key)) ?? ThemeColor.Black);
            resolved[token.Key] = color;
            return color;
        }

        foreach (var token in ThemeTokens.All)
            Get(token);
        return resolved;
    }

    /// <summary>
    /// Whether the theme sets the color itself rather than taking it from the built-in theme or deriving it.
    /// </summary>
    public static bool IsSet(ThemeDefinition theme, ThemeToken token) =>
        ThemeColor.Parse(theme.Colors.GetValueOrDefault(token.Key)) != null;
}
