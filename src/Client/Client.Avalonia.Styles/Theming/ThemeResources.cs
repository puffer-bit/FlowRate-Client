using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Client.Core.Settings.Themes;

namespace Client.Avalonia.Styles.Theming;

/// <summary>
/// The resources of a theme: a color resource for every token ("Color" + key), the brushes the views use, the
/// toolkit keys the application restyles, and the shadows. Built from the colors of the theme, so a theme of the
/// user and a built-in one are drawn the same way.
/// </summary>
/// <remarks>
/// The dictionary is put into the application resources by the App markup (with the dark built-in theme) and
/// replaced as a whole when the theme changes: every change of the application resources makes all windows look
/// their resources up again, so one swap is cheaper than changing the keys one by one.
/// </remarks>
public sealed class ThemeResources : ResourceDictionary
{
    // How see-through the colors that lie over others are, in alpha of 255
    private const byte OverlayAlpha = 0x30;
    private const byte OverlaySubtleAlpha = 0x15;
    private const byte OverlayStrongAlpha = 0xE6;

    /// <summary>
    /// The dark built-in theme: what the App markup starts with until the settings are read.
    /// </summary>
    public ThemeResources() : this(ThemePresets.Dark)
    {
    }

    public ThemeResources(ThemeDefinition theme)
    {
        Theme = theme;
        Fill(ThemeResolver.Resolve(theme), theme.Brightness == ThemeBrightness.Dark);
    }

    public ThemeDefinition Theme { get; }

    /// <summary>
    /// The color of the toolkit (Avalonia) for a color of a theme.
    /// </summary>
    public static Color ToColor(ThemeColor color, byte alpha = 0xFF) => Color.FromArgb(alpha, color.R, color.G, color.B);

    private void Fill(IReadOnlyDictionary<string, ThemeColor> palette, bool isDark)
    {
        ThemeColor Get(ThemeToken token) => palette[token.Key];
        Color C(ThemeToken token, byte alpha = 0xFF) => ToColor(Get(token), alpha);
        T Pick<T>(T dark, T light) => isDark ? dark : light;

        void Brush(string key, Color color, double opacity = 1) => this[key] = new SolidColorBrush(color, opacity);
        void TokenBrush(string key, ThemeToken token, double opacity = 1) => Brush(key, C(token), opacity);

        // --- Colors of the tokens, for views that take a color or a brush of their own opacity ---
        foreach (var token in ThemeTokens.All)
            this[token.ResourceKey] = C(token);

        var overlay = C(ThemeTokens.Overlay, OverlayAlpha);
        var overlaySubtle = C(ThemeTokens.Overlay, OverlaySubtleAlpha);
        var overlayStrong = C(ThemeTokens.Overlay, OverlayStrongAlpha);
        this[ThemeTokens.Overlay.ResourceKey] = overlay;
        this["ColorOverlaySubtle"] = overlaySubtle;
        // The old name of the accent, still used by the logo in the icon resources, which are not edited
        this["ColorPrimary"] = C(ThemeTokens.Accent);
        this["ColorOverlayStrong"] = overlayStrong;

        // The glows of the session backdrop fade into their own color with no opacity left, which keeps their
        // rim from turning gray
        void Glow(ThemeToken token, byte alpha, string brushKey)
        {
            var color = C(token, alpha);
            var edge = C(token, 0);
            this[token.ResourceKey] = color;
            this[token.ResourceKey + "Edge"] = edge;
            // A straight fade leaves a cone with a visible rim; a bell-shaped fade melts into the backdrop
            var stops = new GradientStops();
            const int steps = 10;
            for (var i = 0; i <= steps; i++)
            {
                var offset = (double)i / steps;
                var strength = Math.Exp(-4.5 * offset * offset) * (1 - offset);
                stops.Add(new GradientStop(C(token, (byte)Math.Round(alpha * strength)), offset));
            }
            this[brushKey] = new RadialGradientBrush { GradientStops = stops };
        }
        Glow(ThemeTokens.SessionGlowFar, Pick<byte>(0x80, 0x99), "SessionGlowFarBrush");
        Glow(ThemeTokens.SessionGlowMiddle, Pick<byte>(0x4D, 0x59), "SessionGlowMiddleBrush");
        Glow(ThemeTokens.SessionGlowNear, Pick<byte>(0x52, 0x4D), "SessionGlowNearBrush");

        // --- Surfaces ---
        TokenBrush("BackgroundBrush", ThemeTokens.Background);
        TokenBrush("SurfaceBrush", ThemeTokens.Surface);
        TokenBrush("SurfaceRaisedBrush", ThemeTokens.SurfaceRaised);
        TokenBrush("SurfaceAltBrush", ThemeTokens.SurfaceAlt);
        TokenBrush("FlyoutBackgroundBrush", ThemeTokens.Flyout);
        TokenBrush("FlyoutBorderBrush", ThemeTokens.FlyoutBorder);
        // Lines between the parts of the window. The long one beside the side panel fades out at its ends
        TokenBrush("DividerBrush", ThemeTokens.Divider);
        var divider = C(ThemeTokens.Divider);
        var dividerEdge = C(ThemeTokens.Divider, 0);
        this["DividerFadeVerticalBrush"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(dividerEdge, 0), new GradientStop(divider, 0.08),
                new GradientStop(divider, 0.92), new GradientStop(dividerEdge, 1)
            }
        };
        // The splitter of the side panel under the pointer and while dragged
        TokenBrush("PaneSplitterHoverBrush", ThemeTokens.Accent, 0.7);
        TokenBrush("PaneSplitterPressedBrush", ThemeTokens.Accent);
        // Settings: the panel that groups the rows of a section; the border also draws row separators and header lines
        TokenBrush("SettingsCardBackgroundBrush", ThemeTokens.Surface);
        TokenBrush("SettingsCardBorderBrush", ThemeTokens.SurfaceRaised);
        Brush("OverlayBrush", overlay);
        Brush("OverlayStrongBrush", overlayStrong);
        // Dims the window behind an in-window dialog, in every theme
        Brush("DialogBackdropBrush", Color.FromArgb(0x80, 0, 0, 0));
        TokenBrush("DialogBorderBrush", ThemeTokens.Border);
        TokenBrush("SessionBackdropBrush", ThemeTokens.SessionBackdrop);

        // --- Text ---
        TokenBrush("PrimaryTextBrush", ThemeTokens.TextPrimary);
        TokenBrush("SecondaryTextBrush", ThemeTokens.TextSecondary);
        TokenBrush("OnAccentTextBrush", ThemeTokens.TextOnAccent);
        TokenBrush("LinkTextBrush", ThemeTokens.Link);
        TokenBrush("SelectionForegroundBrush", ThemeTokens.AccentHover);
        // Text selection in every text box and selectable text; the Fluent default is blue
        TokenBrush("TextSelectionBrush", ThemeTokens.Selection);
        TokenBrush("TextControlSelectionHighlightColor", ThemeTokens.Selection);
        // The description of a setting that cannot be changed: one step below its title, which is already secondary
        TokenBrush("SettingsRowDisabledDescriptionBrush", ThemeTokens.TextSecondary, 0.6);
        // The save icon of a desktop: drawn in the color of the text
        TokenBrush("DesktopSaveIconBrush", ThemeTokens.TextPrimary);

        // --- Accent ---
        TokenBrush("AccentBrush", ThemeTokens.Accent);
        TokenBrush("AccentHoverBrush", ThemeTokens.AccentHover);
        TokenBrush("AccentPressedBrush", ThemeTokens.AccentPressed);
        TokenBrush("ProgressRingBrush", ThemeTokens.Accent);
        // The roller of the appearance settings icon: the main color, a shade darker
        TokenBrush("AppearanceIconBrush", ThemeTokens.AccentPressed);
        TokenBrush("ListBoxItemSelectedBrush", ThemeTokens.Accent);
        TokenBrush("ButtonDisabledBrush", ThemeTokens.ButtonDisabled);
        // The flash of a row the settings search has scrolled to
        TokenBrush("SettingsRowHighlightBrush", ThemeTokens.Accent, 0.22);

        // --- Controls ---
        TokenBrush("SecondaryButtonBorderBrush", ThemeTokens.Secondary);
        TokenBrush("SecondaryButtonPressedBorderBrush", ThemeTokens.SecondaryPressed);
        Brush("PeerItemHoverBrush", overlaySubtle);
        Brush("PeerItemSelectedBrush", overlay);
        Brush("MessageBoxDetailBrush", overlaySubtle);
        // Scroll bar thumb: faint at rest, brighter under the pointer, accent while dragged
        TokenBrush("ScrollBarThumbBrush", ThemeTokens.TextSecondary, 0.6);
        TokenBrush("ScrollBarThumbHoverBrush", ThemeTokens.TextTertiary);
        TokenBrush("ScrollBarThumbPressedBrush", ThemeTokens.Accent);
        // Slider: faint unfilled track, neutral thumb ring, gray fill while disabled
        Brush("SliderTrackBrush", overlay);
        TokenBrush("SliderThumbBrush", ThemeTokens.SliderThumb);
        TokenBrush("SliderThumbBorderBrush", ThemeTokens.Border);
        TokenBrush("SliderDisabledBrush", ThemeTokens.ControlDisabled);
        Brush("ToggleSwitchTrackBrush", overlay);
        TokenBrush("ToggleSwitchBorderBrush", ThemeTokens.Border);
        TokenBrush("ToggleSwitchDisabledBrush", ThemeTokens.ControlDisabled);
        // Color picker: the ring of a thumb and the line around it lie on any color, so they are the same in every
        // theme; the line around a swatch keeps a color close to the surface apart from it
        Brush("ColorThumbRingBrush", Colors.White);
        Brush("ColorThumbOutlineBrush", Colors.Black, 0.35);
        TokenBrush("ColorSwatchBorderBrush", ThemeTokens.Border);
        // Flyout menus: item hover and press overlays, red tints for destructive items, keycaps of hot keys
        Brush("MenuItemHoverBrush", overlaySubtle);
        Brush("MenuItemPressedBrush", overlay);
        TokenBrush("MenuItemDangerHoverBrush", ThemeTokens.Error, 0.15);
        TokenBrush("MenuItemDangerPressedBrush", ThemeTokens.Error, 0.25);
        Brush("KeycapBackgroundBrush", overlaySubtle, 0.5);
        Brush("KeycapBorderBrush", overlaySubtle);
        // Keys are hints next to the label: well below secondary text, barely outlined
        TokenBrush("KeycapForegroundBrush", ThemeTokens.TextSecondary, Pick(0.9, 0.6));
        // The field that shows and records the keys of a hot key: outlined in the accent, fully while recording
        Brush("HotKeyFieldBackgroundBrush", overlaySubtle);
        TokenBrush("HotKeyFieldBorderBrush", ThemeTokens.Accent, 0.5);
        TokenBrush("HotKeyFieldRecordingBrush", ThemeTokens.Accent);

        // --- States ---
        TokenBrush("WarningBrush", ThemeTokens.Warning);
        TokenBrush("InfoBrush", ThemeTokens.Info);
        TokenBrush("ErrorBrush", ThemeTokens.Error);
        TokenBrush("SuccessBrush", ThemeTokens.Success);
        TokenBrush("OverdriveBrush", ThemeTokens.Overdrive);
        TokenBrush("StatusSleepingBrush", ThemeTokens.StatusSleeping);
        TokenBrush("AfkActiveBackgroundBrush", ThemeTokens.AfkActive);
        TokenBrush("AvatarDeletedBrush", ThemeTokens.AvatarDeleted);
        // Banners: a faint plate with an outline of the same color
        TokenBrush("WarningBannerBackgroundBrush", ThemeTokens.Warning, 0.12);
        TokenBrush("WarningBannerBorderBrush", ThemeTokens.Warning, 0.6);
        TokenBrush("InfoBannerBackgroundBrush", ThemeTokens.Info, 0.12);
        TokenBrush("InfoBannerBorderBrush", ThemeTokens.Info, 0.6);
        // Backgrounds of the notifications inside a hybrid session, by their kind
        TokenBrush("PopUpWarningBrush", ThemeTokens.PopUpWarning);
        TokenBrush("PopUpInfoBrush", ThemeTokens.PopUpInfo);
        TokenBrush("PopUpSuccessBrush", ThemeTokens.PopUpSuccess);
        TokenBrush("PopUpErrorBrush", ThemeTokens.PopUpError);
        TokenBrush("PopUpLoadingBrush", ThemeTokens.PopUpLoading);
        TokenBrush("PopUpQuestionBrush", ThemeTokens.PopUpQuestion);

        // --- Chat ---
        // Mentions: a name in the text, the current user's one, and a message calling them
        TokenBrush("MentionTextBrush", ThemeTokens.Mention);
        TokenBrush("MentionBackgroundBrush", ThemeTokens.Accent, 0.15);
        TokenBrush("MentionSelfTextBrush", ThemeTokens.Warning);
        TokenBrush("MentionSelfBackgroundBrush", ThemeTokens.Warning, 0.2);
        TokenBrush("MessageMentionedBackgroundBrush", ThemeTokens.Warning, Pick(0.16, 0.22));
        TokenBrush("MessageMentionedHoverBrush", ThemeTokens.Warning, Pick(0.24, 0.32));
        TokenBrush("MessageMentionedBarBrush", ThemeTokens.Warning);
        // Unread counters in the list of chats; a mention one gets through a muted chat
        TokenBrush("UnreadBadgeBrush", ThemeTokens.Accent);
        TokenBrush("UnreadBadgeTextBrush", ThemeTokens.TextOnAccent);
        TokenBrush("MentionBadgeBrush", ThemeTokens.Danger);
        TokenBrush("MentionBadgeTextBrush", ThemeTokens.TextOnAccent);
        // Replies and the message jumped to
        TokenBrush("MsgReplyBrush", ThemeTokens.Accent, 0.10);
        TokenBrush("MsgReplyHoverBrush", ThemeTokens.Accent, 0.18);
        TokenBrush("MsgReplyPressedBrush", ThemeTokens.Accent, 0.26);
        TokenBrush("MsgHighlightBrush", ThemeTokens.Accent, 0.22);
        // Bubbles: the user's own in a deep accent with light text, dimmed while on their way
        TokenBrush("MsgBubbleMineBrush", ThemeTokens.ChatBubbleMine);
        TokenBrush("MsgBubbleMinePendingBrush", ThemeTokens.ChatBubbleMine, 0.55);
        TokenBrush("MsgBubbleMineMetaBrush", ThemeTokens.TextOnAccent, 0.75);
        TokenBrush("MsgBubbleMineTextBrush", ThemeTokens.TextOnAccent);
        // On it: the plate of a quote, of a file and the track of its progress, tints of its text
        TokenBrush("MsgBubbleMinePlateBrush", ThemeTokens.TextOnAccent, 0.15);
        TokenBrush("MsgBubbleMinePlateHoverBrush", ThemeTokens.TextOnAccent, 0.22);
        TokenBrush("MsgBubbleMinePlatePressedBrush", ThemeTokens.TextOnAccent, 0.10);
        TokenBrush("MsgBubbleMineIconBrush", ThemeTokens.TextOnAccent, 0.20);
        TokenBrush("MsgBubbleMineTrackBrush", ThemeTokens.TextOnAccent, 0.25);
        // What lies on a picture has to be read on any of them, so it is the same in every theme
        Brush("MediaTextBrush", Colors.White);
        Brush("MediaTrackBrush", Colors.White, 0.2);
        Brush("MediaDimBrush", Colors.Black, 0.25);
        Brush("MediaPlateBrush", Colors.Black, 0.5);
        Brush("MediaButtonBrush", Colors.Black, 0.55);
        Brush("MediaButtonHoverBrush", Colors.Black, 0.7);

        // --- Sessions list: category headers and the marks of a session being dragged ---
        TokenBrush("SessionCategoryTextBrush", ThemeTokens.TextSecondary);
        TokenBrush("SessionCategoryHoverTextBrush", ThemeTokens.TextPrimary);
        TokenBrush("SessionDropIndicatorBrush", ThemeTokens.AccentHover);
        TokenBrush("SessionDropTargetBrush", ThemeTokens.Accent, 0.25);
        Brush("SessionDragSourceBrush", overlay);
        TokenBrush("SessionDragGhostBrush", ThemeTokens.Flyout);
        TokenBrush("SessionDragGhostBorderBrush", ThemeTokens.Accent);

        // --- Shadows of what floats over the content ---
        this["SessionDragShadow"] = BoxShadows.Parse(Pick("0 8 24 0 #66000000, 0 2 6 0 #40000000",
            "0 8 24 0 #24000000, 0 2 6 0 #14000000"));
        // Three heights: low for buttons floating over the content, medium for toasts and suggestion lists,
        // high for dialogs and popup menus. Softer on a light background, where a dark shadow reads as dirt
        var elevationLow = BoxShadows.Parse(Pick("0 2 10 0 #40000000", "0 2 8 0 #1F000000"));
        var elevationMedium = BoxShadows.Parse(Pick("0 4 16 0 #4D000000, 0 1 3 0 #26000000",
            "0 4 16 0 #1A000000, 0 1 3 0 #12000000"));
        var elevationHigh = BoxShadows.Parse(Pick("0 8 24 0 #66000000", "0 8 24 0 #29000000, 0 2 6 0 #14000000"));
        this["ElevationLowShadow"] = elevationLow;
        this["ElevationMediumShadow"] = elevationMedium;
        this["ElevationHighShadow"] = elevationHigh;
        // The names the views used before the heights
        this["DialogShadow"] = elevationHigh;
        this["FloatingButtonShadow"] = elevationLow;
        // The frame of the settings while the experimental features are on: orange, between the warning and the
        // error colors of the theme, so it follows the theme and still reads as a caution
        var experimental = ToColor(Get(ThemeTokens.Warning).Mix(Get(ThemeTokens.Error), 0.4));
        Brush("ExperimentalFrameBrush", experimental);
        this["ExperimentalGlowShadow"] = new BoxShadows(new BoxShadow
        {
            Blur = 14,
            Color = Color.FromArgb(Pick<byte>(0x4D, 0x33), experimental.R, experimental.G, experimental.B),
        });
        // Of a window that draws its own frame; has to fit into the shadow width of its decorations
        this["WindowShadow"] = BoxShadows.Parse("0 6 24 0 #8C000000");

        // --- Keys of the Fluent theme the application restyles ---
        TokenBrush("SystemRegionBrush", ThemeTokens.Surface);
        TokenBrush("SystemControlBackgroundAltHighBrush", Pick(ThemeTokens.Surface, ThemeTokens.Background));
        TokenBrush("SolidBackgroundFillColorBase", ThemeTokens.Accent);
        TokenBrush("WindowDefaultBackground", Pick(ThemeTokens.Accent, ThemeTokens.Surface));
        TokenBrush("ComboBoxDropDownBackground", ThemeTokens.SurfaceRaised);
        TokenBrush("ComboBoxDropDownBorderBrush", ThemeTokens.Border);
        Brush("ComboBoxItemBackgroundPointerOver", overlaySubtle);
        Brush("ComboBoxItemBackgroundPressed", overlay);
        TokenBrush("SystemControlForegroundBaseHighBrush", ThemeTokens.TextPrimary);
        TokenBrush("SystemControlHighlightForegroundBaseHighBrush", ThemeTokens.TextPrimary);
        TokenBrush("SystemControlForegroundBaseMediumBrush", ThemeTokens.TextSecondary);
        TokenBrush("SystemControlHighlightListAccentLowBrush", ThemeTokens.TextPrimary);

        // The accent of the Fluent controls the application does not restyle
        var accent = Get(ThemeTokens.Accent);
        this["SystemAccentColor"] = C(ThemeTokens.Accent);
        this["SystemAccentColorLight1"] = C(ThemeTokens.AccentHover);
        this["SystemAccentColorLight2"] = ToColor(accent.Mix(ThemeColor.White, Pick(0.2, 0.35)));
        this["SystemAccentColorLight3"] = ToColor(accent.Mix(ThemeColor.White, Pick(0.35, 0.6)));
        this["SystemAccentColorDark1"] = C(ThemeTokens.AccentPressed);
        this["SystemAccentColorDark2"] = ToColor(accent.Mix(ThemeColor.Black, 0.3));
        this["SystemAccentColorDark3"] = ToColor(accent.Mix(ThemeColor.Black, 0.45));

        // Check boxes, checked and indeterminate alike
        foreach (var state in new[] { "Checked", "Indeterminate" })
        {
            foreach (var part in new[] { "BackgroundFill", "BackgroundStroke" })
            {
                TokenBrush($"CheckBoxCheck{part}{state}", ThemeTokens.Accent);
                TokenBrush($"CheckBoxCheck{part}{state}PointerOver", ThemeTokens.AccentHover);
                TokenBrush($"CheckBoxCheck{part}{state}Pressed", ThemeTokens.AccentPressed);
            }

            TokenBrush($"CheckBoxCheckGlyphForeground{state}", ThemeTokens.TextOnAccent);
            TokenBrush($"CheckBoxCheckGlyphForeground{state}PointerOver", ThemeTokens.TextOnAccent);
            TokenBrush($"CheckBoxCheckGlyphForeground{state}Pressed", ThemeTokens.TextOnAccent);
        }
    }
}
