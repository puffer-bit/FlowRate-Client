namespace Client.Core.Settings.Themes;

/// <summary>
/// Whether a theme is dark or light. It decides the shades the theme derives from its colors and the variant the
/// controls of the toolkit are drawn in.
/// </summary>
// Stored as a number, so the values must not be renumbered
public enum ThemeBrightness
{
    Dark = 0,
    Light = 1
}

/// <summary>
/// A theme: its colors by the keys of <see cref="ThemeTokens"/>, each as "#RRGGBB". A color the theme does not set
/// is taken from the built-in theme of the same brightness, or derived from the other colors when the token is
/// derived (<see cref="ThemeToken.IsDerived"/>).
/// </summary>
public sealed record ThemeDefinition
{
    /// <summary>
    /// <see cref="ThemeIds.Dark"/> or <see cref="ThemeIds.Light"/> for a built-in theme, a new GUID for one of the user.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// Name the user gave; empty for a built-in theme, whose name is a text of the interface.
    /// </summary>
    public string Name { get; init; } = "";

    public ThemeBrightness Brightness { get; init; } = ThemeBrightness.Dark;

    /// <summary>
    /// Colors by token key. Keys this build does not know are kept, so a theme made in a newer one survives a round
    /// trip.
    /// </summary>
    public IReadOnlyDictionary<string, string> Colors { get; init; } = new Dictionary<string, string>();

    public bool IsBuiltIn => ThemeIds.IsBuiltIn(Id);

    /// <summary>
    /// The theme with one color set, or taken back to what it would be without it when <paramref name="color"/> is
    /// null.
    /// </summary>
    public ThemeDefinition WithColor(string tokenKey, ThemeColor? color)
    {
        var colors = new Dictionary<string, string>(Colors);
        if (color is { } value)
            colors[tokenKey] = value.ToString();
        else
            colors.Remove(tokenKey);
        return this with { Colors = colors };
    }

    /// <summary>
    /// A copy of the user to change: a new id, the given name, and every color of this theme as it is resolved, so
    /// the copy looks the same even if the built-in themes change later.
    /// </summary>
    public ThemeDefinition CopyAs(string name)
    {
        var palette = ThemeResolver.Resolve(this);
        var colors = new Dictionary<string, string>(Colors);
        foreach (var token in ThemeTokens.All)
        {
            // Derived colors stay derived: the copy follows its own base colors when they are changed
            if (!token.IsDerived)
                colors[token.Key] = palette[token.Key].ToString();
        }

        return new ThemeDefinition
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            Brightness = Brightness,
            Colors = colors
        };
    }
}

/// <summary>
/// Ids of the built-in themes and of the choice that follows the operating system.
/// </summary>
public static class ThemeIds
{
    public const string Dark = "dark";
    public const string Light = "light";

    /// <summary>
    /// Not a theme: the choice to follow the operating system with the themes chosen for its dark and light mode.
    /// </summary>
    public const string System = "system";

    public static bool IsBuiltIn(string id) => id is Dark or Light;
}
