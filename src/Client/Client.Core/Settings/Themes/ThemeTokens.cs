namespace Client.Core.Settings.Themes;

/// <summary>
/// The groups the colors of a theme are shown in by the editor.
/// </summary>
public enum ThemeTokenGroup
{
    Surfaces,
    Text,
    Accent,
    Controls,
    States,
    Notifications,
    SessionBackdrop
}

/// <summary>
/// A color of a theme named by what it is for, not by what it looks like: "the background of cards", not "dark gray
/// number 3". The views refer to it as the resource "Color" + <see cref="Key"/>; the brushes built on it are listed in
/// the theme resources of the styles.
/// </summary>
/// <param name="Key">Stored in themes and shared with other users, so it must not be renamed.</param>
/// <param name="Derive">
/// For a derived color: how it follows from the other colors of the theme when the theme does not set it. A base
/// color has none and is taken from the built-in theme of the same brightness instead.
/// </param>
public sealed record ThemeToken(string Key, ThemeTokenGroup Group,
    Func<ThemeTokens.Lookup, ThemeBrightness, ThemeColor>? Derive = null)
{
    /// <summary>
    /// Whether the color follows from others unless it is set: the editor shows it as an advanced one.
    /// </summary>
    public bool IsDerived => Derive != null;

    /// <summary>
    /// The resource key of the color in the application.
    /// </summary>
    public string ResourceKey => "Color" + Key;
}

/// <summary>
/// Every color a theme has. The values of the built-in themes are in <see cref="ThemePresets"/>.
/// </summary>
public static class ThemeTokens
{
    /// <summary>
    /// Finds another color of the theme being resolved.
    /// </summary>
    public delegate ThemeColor Lookup(ThemeToken token);

    // Shades of white and black that turn a color into its hovered, pressed and disabled ones
    private const double HoverShade = 0.11;
    private const double PressedShade = 0.15;
    private const double DisabledShade = 0.38;
    private static readonly ThemeColor DisabledGray = new(0xBD, 0xBD, 0xBD);

    // Derivations run only after all the fields are set, so a color declared further down is never null there:
    // the "!" on such references only tells that to the compiler.

    // --- Surfaces ---
    /// <summary>The page behind everything: lists, panels of the main window, mobile pages.</summary>
    public static readonly ThemeToken Background = new("Background", ThemeTokenGroup.Surfaces);
    /// <summary>What lies on the background: the chat, the composer, cards of the settings.</summary>
    public static readonly ThemeToken Surface = new("Surface", ThemeTokenGroup.Surfaces);
    /// <summary>A step above the surface: fields, separators, the borders of cards.</summary>
    public static readonly ThemeToken SurfaceRaised = new("SurfaceRaised", ThemeTokenGroup.Surfaces);
    /// <summary>Another step: choice cards, the thumbs of sliders.</summary>
    public static readonly ThemeToken SurfaceAlt = new("SurfaceAlt", ThemeTokenGroup.Surfaces);
    /// <summary>Menus, flyouts and notifications that float over the window.</summary>
    public static readonly ThemeToken Flyout = new("Flyout", ThemeTokenGroup.Surfaces);
    /// <summary>The border of menus and flyouts.</summary>
    public static readonly ThemeToken FlyoutBorder = new("FlyoutBorder", ThemeTokenGroup.Surfaces,
        (get, brightness) => brightness == ThemeBrightness.Dark ? get(SurfaceAlt) : get(Border!));
    /// <summary>
    /// The lines between the parts of the window: around the side panel, under the top bar, above the status bar,
    /// in the settings. The background with a little of the text, so it shows in any theme without standing out.
    /// </summary>
    public static readonly ThemeToken Divider = new("Divider", ThemeTokenGroup.Surfaces,
        (get, brightness) => get(Background).Mix(get(TextPrimary!), brightness == ThemeBrightness.Dark ? 0.1 : 0.12));

    // --- Text ---
    public static readonly ThemeToken TextPrimary = new("TextPrimary", ThemeTokenGroup.Text);
    public static readonly ThemeToken TextSecondary = new("TextSecondary", ThemeTokenGroup.Text);
    /// <summary>Hints below secondary text: times of messages, date separators.</summary>
    public static readonly ThemeToken TextTertiary = new("TextTertiary", ThemeTokenGroup.Text);
    /// <summary>Text on filled accent, danger and save buttons and on selected items.</summary>
    public static readonly ThemeToken TextOnAccent = new("TextOnAccent", ThemeTokenGroup.Text);
    public static readonly ThemeToken Link = new("Link", ThemeTokenGroup.Text, (get, _) => get(AccentHover!));
    /// <summary>A name mentioned in a message.</summary>
    public static readonly ThemeToken Mention = new("Mention", ThemeTokenGroup.Text, (get, _) => get(AccentHover!));
    /// <summary>Behind selected text.</summary>
    public static readonly ThemeToken Selection = new("Selection", ThemeTokenGroup.Text, (get, _) => get(Accent!));

    // --- Accent ---
    public static readonly ThemeToken Accent = new("Accent", ThemeTokenGroup.Accent);
    public static readonly ThemeToken AccentHover = new("AccentHover", ThemeTokenGroup.Accent,
        (get, brightness) => get(Accent).Mix(ThemeColor.White, brightness == ThemeBrightness.Dark ? HoverShade : 0.2));
    public static readonly ThemeToken AccentPressed = new("AccentPressed", ThemeTokenGroup.Accent,
        (get, _) => get(Accent).Mix(ThemeColor.Black, PressedShade));
    /// <summary>The faint accent of disabled buttons and table headers: mostly the surface it lies on.</summary>
    public static readonly ThemeToken AccentMuted = new("AccentMuted", ThemeTokenGroup.Accent,
        (get, brightness) => get(Accent).Mix(get(Surface), brightness == ThemeBrightness.Dark ? 0.5 : 0.85));
    /// <summary>The bubbles of the user's own messages.</summary>
    public static readonly ThemeToken ChatBubbleMine = new("ChatBubbleMine", ThemeTokenGroup.Accent,
        (get, _) => get(Accent).Mix(ThemeColor.Black, 0.3));

    // --- Controls ---
    /// <summary>The outline of an ordinary button and of toggle buttons.</summary>
    public static readonly ThemeToken Secondary = new("Secondary", ThemeTokenGroup.Controls);
    /// <summary>That outline while pressed: stands out against the window.</summary>
    public static readonly ThemeToken SecondaryPressed = new("SecondaryPressed", ThemeTokenGroup.Controls,
        (get, brightness) => brightness == ThemeBrightness.Dark
            ? get(Secondary).Mix(ThemeColor.White, 0.6)
            : get(Secondary).Mix(ThemeColor.Black, 0.2));
    /// <summary>Borders of dialogs, combo boxes, swatches and switches.</summary>
    public static readonly ThemeToken Border = new("Border", ThemeTokenGroup.Controls);
    /// <summary>Filled buttons that cannot be pressed.</summary>
    public static readonly ThemeToken ButtonDisabled = new("ButtonDisabled", ThemeTokenGroup.Controls,
        (get, brightness) => brightness == ThemeBrightness.Dark ? get(AccentMuted) : get(Border));
    /// <summary>Sliders and switches that cannot be changed.</summary>
    public static readonly ThemeToken ControlDisabled = new("ControlDisabled", ThemeTokenGroup.Controls);
    public static readonly ThemeToken SliderThumb = new("SliderThumb", ThemeTokenGroup.Controls,
        (get, brightness) => brightness == ThemeBrightness.Dark ? get(SurfaceAlt) : get(Surface));
    /// <summary>
    /// Hover and selection tints, faint tracks. Drawn see-through over what lies below, so it is best close to
    /// the primary text.
    /// </summary>
    public static readonly ThemeToken Overlay = new("Overlay", ThemeTokenGroup.Controls, (get, _) => get(TextPrimary));

    // --- States ---
    public static readonly ThemeToken Success = new("Success", ThemeTokenGroup.States);
    public static readonly ThemeToken Warning = new("Warning", ThemeTokenGroup.States);
    public static readonly ThemeToken Error = new("Error", ThemeTokenGroup.States);
    public static readonly ThemeToken Info = new("Info", ThemeTokenGroup.States);
    /// <summary>Buttons that delete or leave.</summary>
    public static readonly ThemeToken Danger = new("Danger", ThemeTokenGroup.States);
    public static readonly ThemeToken DangerHover = new("DangerHover", ThemeTokenGroup.States,
        (get, _) => get(Danger).Mix(ThemeColor.White, HoverShade));
    public static readonly ThemeToken DangerPressed = new("DangerPressed", ThemeTokenGroup.States,
        (get, _) => get(Danger).Mix(ThemeColor.Black, PressedShade));
    // Disabled buttons of a light theme are gray whatever their color is
    public static readonly ThemeToken DangerDisabled = new("DangerDisabled", ThemeTokenGroup.States,
        (get, brightness) => brightness == ThemeBrightness.Dark
            ? get(Danger).Mix(ThemeColor.Black, DisabledShade)
            : DisabledGray);
    /// <summary>Buttons that save or confirm.</summary>
    public static readonly ThemeToken Save = new("Save", ThemeTokenGroup.States);
    public static readonly ThemeToken SaveHover = new("SaveHover", ThemeTokenGroup.States,
        (get, _) => get(Save).Mix(ThemeColor.White, HoverShade));
    public static readonly ThemeToken SavePressed = new("SavePressed", ThemeTokenGroup.States,
        (get, _) => get(Save).Mix(ThemeColor.Black, PressedShade));
    public static readonly ThemeToken SaveDisabled = new("SaveDisabled", ThemeTokenGroup.States,
        (get, brightness) => brightness == ThemeBrightness.Dark
            ? get(Save).Mix(ThemeColor.Black, DisabledShade)
            : DisabledGray);
    /// <summary>Playback louder than the original.</summary>
    public static readonly ThemeToken Overdrive = new("Overdrive", ThemeTokenGroup.States);
    /// <summary>The moon of the sleeping status, apart from the yellow of away.</summary>
    public static readonly ThemeToken StatusSleeping = new("StatusSleeping", ThemeTokenGroup.States);
    /// <summary>Behind the away button while away is on.</summary>
    public static readonly ThemeToken AfkActive = new("AfkActive", ThemeTokenGroup.States);
    /// <summary>Behind the ghost a deleted user has instead of an avatar.</summary>
    public static readonly ThemeToken AvatarDeleted = new("AvatarDeleted", ThemeTokenGroup.States);

    // --- Notifications inside a session, by their kind ---
    public static readonly ThemeToken PopUpWarning = new("PopUpWarning", ThemeTokenGroup.Notifications);
    public static readonly ThemeToken PopUpInfo = new("PopUpInfo", ThemeTokenGroup.Notifications);
    public static readonly ThemeToken PopUpSuccess = new("PopUpSuccess", ThemeTokenGroup.Notifications);
    public static readonly ThemeToken PopUpError = new("PopUpError", ThemeTokenGroup.Notifications);
    public static readonly ThemeToken PopUpLoading = new("PopUpLoading", ThemeTokenGroup.Notifications);
    public static readonly ThemeToken PopUpQuestion = new("PopUpQuestion", ThemeTokenGroup.Notifications);

    // --- The backdrop of a hybrid session: a quiet base and three soft glows over it, the farthest first ---
    public static readonly ThemeToken SessionBackdrop = new("SessionBackdrop", ThemeTokenGroup.SessionBackdrop);
    public static readonly ThemeToken SessionGlowFar = new("SessionGlowFar", ThemeTokenGroup.SessionBackdrop,
        (get, brightness) => brightness == ThemeBrightness.Dark
            ? get(Accent).Mix(get(Surface), 0.5)
            : get(Accent).Mix(ThemeColor.White, 0.62));
    public static readonly ThemeToken SessionGlowMiddle = new("SessionGlowMiddle", ThemeTokenGroup.SessionBackdrop);
    public static readonly ThemeToken SessionGlowNear = new("SessionGlowNear", ThemeTokenGroup.SessionBackdrop,
        (get, brightness) => brightness == ThemeBrightness.Dark
            ? get(AccentPressed)
            : get(Accent).Mix(ThemeColor.White, HoverShade));

    /// <summary>
    /// Every token, in the order the editor shows them.
    /// </summary>
    public static IReadOnlyList<ThemeToken> All { get; } =
    [
        Background, Surface, SurfaceRaised, SurfaceAlt, Flyout, FlyoutBorder, Divider,
        TextPrimary, TextSecondary, TextTertiary, TextOnAccent, Link, Mention, Selection,
        Accent, AccentHover, AccentPressed, AccentMuted, ChatBubbleMine,
        Secondary, SecondaryPressed, Border, ButtonDisabled, ControlDisabled, SliderThumb, Overlay,
        Success, Warning, Error, Info, Danger, DangerHover, DangerPressed, DangerDisabled,
        Save, SaveHover, SavePressed, SaveDisabled, Overdrive, StatusSleeping, AfkActive, AvatarDeleted,
        PopUpWarning, PopUpInfo, PopUpSuccess, PopUpError, PopUpLoading, PopUpQuestion,
        SessionBackdrop, SessionGlowFar, SessionGlowMiddle, SessionGlowNear
    ];

    private static readonly Dictionary<string, ThemeToken> ByKey = All.ToDictionary(token => token.Key);

    public static ThemeToken? Find(string key) => ByKey.GetValueOrDefault(key);
}
