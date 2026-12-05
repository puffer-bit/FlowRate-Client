namespace Client.Core.Settings.Themes;

/// <summary>
/// The built-in themes. They set every base color; derived ones follow from those.
/// </summary>
public static class ThemePresets
{
    public static ThemeDefinition Dark { get; } = new()
    {
        Id = ThemeIds.Dark,
        Brightness = ThemeBrightness.Dark,
        Colors = new Dictionary<string, string>
        {
            [ThemeTokens.Background.Key] = "#1E1E1E",
            [ThemeTokens.Surface.Key] = "#232323",
            [ThemeTokens.SurfaceRaised.Key] = "#2F2F2F",
            [ThemeTokens.SurfaceAlt.Key] = "#3D3D3D",
            [ThemeTokens.Flyout.Key] = "#161616",
            [ThemeTokens.TextPrimary.Key] = "#E7E7E7",
            [ThemeTokens.TextSecondary.Key] = "#727272",
            [ThemeTokens.TextTertiary.Key] = "#AAAAAA",
            [ThemeTokens.TextOnAccent.Key] = "#FFFFFF",
            [ThemeTokens.Accent.Key] = "#6C63FF",
            [ThemeTokens.Secondary.Key] = "#808080",
            [ThemeTokens.Border.Key] = "#656565",
            [ThemeTokens.ControlDisabled.Key] = "#808080",
            [ThemeTokens.Success.Key] = "#4CAF50",
            [ThemeTokens.Warning.Key] = "#FFC107",
            [ThemeTokens.Error.Key] = "#FF5252",
            [ThemeTokens.Info.Key] = "#2196F3",
            [ThemeTokens.Danger.Key] = "#D32F2F",
            [ThemeTokens.Save.Key] = "#228B22",
            [ThemeTokens.Overdrive.Key] = "#FF9800",
            [ThemeTokens.StatusSleeping.Key] = "#8AB4FF",
            [ThemeTokens.AfkActive.Key] = "#806515",
            [ThemeTokens.AvatarDeleted.Key] = "#6D6F78",
            [ThemeTokens.PopUpWarning.Key] = "#5C4501",
            [ThemeTokens.PopUpInfo.Key] = "#114A78",
            [ThemeTokens.PopUpSuccess.Key] = "#278A25",
            [ThemeTokens.PopUpError.Key] = "#8A2F25",
            [ThemeTokens.PopUpLoading.Key] = "#363333",
            [ThemeTokens.PopUpQuestion.Key] = "#372152",
            [ThemeTokens.SessionBackdrop.Key] = "#1C1B26",
            [ThemeTokens.SessionGlowMiddle.Key] = "#2B6C8A"
        }
    };

    public static ThemeDefinition Light { get; } = new()
    {
        Id = ThemeIds.Light,
        Brightness = ThemeBrightness.Light,
        Colors = new Dictionary<string, string>
        {
            [ThemeTokens.Background.Key] = "#F5F5F5",
            [ThemeTokens.Surface.Key] = "#FFFFFF",
            [ThemeTokens.SurfaceRaised.Key] = "#E8E8E8",
            [ThemeTokens.SurfaceAlt.Key] = "#F0F0F0",
            [ThemeTokens.Flyout.Key] = "#F9F9F9",
            [ThemeTokens.TextPrimary.Key] = "#000000",
            [ThemeTokens.TextSecondary.Key] = "#666666",
            [ThemeTokens.TextTertiary.Key] = "#999999",
            [ThemeTokens.TextOnAccent.Key] = "#FFFFFF",
            [ThemeTokens.Accent.Key] = "#6C63FF",
            [ThemeTokens.Secondary.Key] = "#CCCCCC",
            [ThemeTokens.Border.Key] = "#CCCCCC",
            [ThemeTokens.ControlDisabled.Key] = "#CCCCCC",
            [ThemeTokens.Success.Key] = "#4CAF50",
            [ThemeTokens.Warning.Key] = "#FFC107",
            [ThemeTokens.Error.Key] = "#FF5252",
            [ThemeTokens.Info.Key] = "#2196F3",
            [ThemeTokens.Danger.Key] = "#D32F2F",
            [ThemeTokens.Save.Key] = "#228B22",
            [ThemeTokens.Overdrive.Key] = "#FF9800",
            [ThemeTokens.StatusSleeping.Key] = "#4A74D9",
            [ThemeTokens.AfkActive.Key] = "#806515",
            [ThemeTokens.AvatarDeleted.Key] = "#9A9CA3",
            [ThemeTokens.PopUpWarning.Key] = "#5C4501",
            [ThemeTokens.PopUpInfo.Key] = "#114A78",
            [ThemeTokens.PopUpSuccess.Key] = "#278A25",
            [ThemeTokens.PopUpError.Key] = "#8A2F25",
            [ThemeTokens.PopUpLoading.Key] = "#363333",
            [ThemeTokens.PopUpQuestion.Key] = "#372152",
            [ThemeTokens.SessionBackdrop.Key] = "#EFEEF8",
            [ThemeTokens.SessionGlowMiddle.Key] = "#7FC4E8"
        }
    };

    public static IReadOnlyList<ThemeDefinition> All { get; } = [Dark, Light];

    /// <summary>
    /// The built-in theme a theme of this brightness falls back to for the colors it does not set.
    /// </summary>
    public static ThemeDefinition For(ThemeBrightness brightness) =>
        brightness == ThemeBrightness.Light ? Light : Dark;

    public static ThemeDefinition? Find(string id) => id switch
    {
        ThemeIds.Dark => Dark,
        ThemeIds.Light => Light,
        _ => null
    };
}
