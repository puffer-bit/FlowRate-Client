using System.Text.Json;
using System.Text.Json.Serialization;
using Client.Application.Ports.Repositories;
using Client.Core.Chat;
using Client.Core.Settings;
using Client.Core.Settings.Themes;
using Dapper;

namespace Client.Database.Sqlite.Repositories;

/// <summary>
/// Keeps the appearance settings as one JSON snapshot. A database of an older build has only the columns each
/// setting used to have; its snapshot is built from them until the first save.
/// </summary>
internal sealed class AppearanceSettingsRepository : IAppearanceSettingsRepository
{
    private readonly SqliteDatabase _database;

    public AppearanceSettingsRepository(SqliteDatabase database)
    {
        _database = database;
    }

    public async Task<AppearanceSettings> LoadAsync()
    {
        await using var connection = await _database.OpenAsync();

        var row = await connection.QueryFirstOrDefaultAsync<LegacyRow>("""
            SELECT Snapshot, ThemeType, LanguageCode, PrimaryColor, SecondaryColor, DangerColor, SaveColor,
                SuccessColor, WarningColor, ErrorColor, IsAnimationEnabled, AnimationSpeed, InterfaceScale,
                UseCustomTitleBar, IsExperimentalEnabled, GroupOnlineChatUsers, ChatMessageLayout
            FROM AppearanceSettings WHERE Id = 1
            """);

        if (row == null)
            return new AppearanceSettings();

        if (row.Snapshot != null && TryRead(row.Snapshot) is { } snapshot)
            return snapshot.Normalize();

        // An unreadable snapshot falls back to the columns as well: they hold what was there before it
        return FromColumns(row).Normalize();
    }

    public async Task SaveAsync(AppearanceSettings settings)
    {
        var snapshot = Write(settings);

        await using var connection = await _database.OpenAsync();
        await connection.ExecuteAsync("""
            INSERT INTO AppearanceSettings (Id, Snapshot) VALUES (1, @snapshot)
            ON CONFLICT (Id) DO UPDATE SET Snapshot = excluded.Snapshot
            """, new { snapshot });
    }

    // The generated JSON context stays out of the methods with Dapper calls: Dapper.AOT does not see what the
    // JSON generator adds, takes such a method for broken and leaves its calls to Reflection.Emit, without a
    // warning. Under NativeAOT that call then crashes the app.
    private static string Write(AppearanceSettings settings) =>
        JsonSerializer.Serialize(AppearanceSnapshot.From(settings), AppearanceJsonContext.Default.AppearanceSnapshot);

    private static AppearanceSettings? TryRead(string snapshot)
    {
        try
        {
            return JsonSerializer.Deserialize(snapshot, AppearanceJsonContext.Default.AppearanceSnapshot)?.ToSettings();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The columns of the builds before the snapshot. ThemeType was 0 dark, 1 light, 3 system; the chosen colors
    // replaced the ones of both themes, so they become themes of the user built on the theme that was shown
    private static AppearanceSettings FromColumns(LegacyRow row)
    {
        var settings = new AppearanceSettings
        {
            Language = row.LanguageCode,
            ThemeId = row.ThemeType switch
            {
                1 => ThemeIds.Light,
                3 => ThemeIds.System,
                _ => ThemeIds.Dark
            },
            Animations = new AnimationSettings
            {
                IsEnabled = row.IsAnimationEnabled,
                Speed = (AnimationSpeed)row.AnimationSpeed
            },
            InterfaceScale = row.InterfaceScale,
            UseCustomTitleBar = row.UseCustomTitleBar,
            IsExperimentalEnabled = row.IsExperimentalEnabled,
            GroupOnlineChatUsers = row.GroupOnlineChatUsers,
            ChatMessageLayout = (ChatMessageLayout)row.ChatMessageLayout
        };

        var colors = new Dictionary<string, string>();
        void Add(ThemeToken token, string? value)
        {
            if (ThemeColor.Parse(value) is { } color)
                colors[token.Key] = color.ToString();
        }
        Add(ThemeTokens.Accent, row.PrimaryColor);
        Add(ThemeTokens.Secondary, row.SecondaryColor);
        Add(ThemeTokens.Danger, row.DangerColor);
        Add(ThemeTokens.Save, row.SaveColor);
        Add(ThemeTokens.Success, row.SuccessColor);
        Add(ThemeTokens.Warning, row.WarningColor);
        Add(ThemeTokens.Error, row.ErrorColor);
        if (colors.Count == 0)
            return settings;

        ThemeDefinition Custom(ThemeBrightness brightness) => new()
        {
            Id = Guid.NewGuid().ToString("N"),
            Brightness = brightness,
            Colors = colors
        };

        if (settings.ThemeId == ThemeIds.System)
        {
            var dark = Custom(ThemeBrightness.Dark);
            var light = Custom(ThemeBrightness.Light);
            return settings with
            {
                CustomThemes = [dark, light],
                SystemDarkThemeId = dark.Id,
                SystemLightThemeId = light.Id
            };
        }

        var theme = Custom(settings.ThemeId == ThemeIds.Light ? ThemeBrightness.Light : ThemeBrightness.Dark);
        return settings with { CustomThemes = [theme], ThemeId = theme.Id };
    }
}

internal sealed record LegacyRow(string? Snapshot, int ThemeType, string? LanguageCode, string? PrimaryColor,
    string? SecondaryColor, string? DangerColor, string? SaveColor, string? SuccessColor, string? WarningColor,
    string? ErrorColor, bool IsAnimationEnabled, int AnimationSpeed, int InterfaceScale, bool UseCustomTitleBar,
    bool IsExperimentalEnabled, bool GroupOnlineChatUsers, int ChatMessageLayout);

/// <summary>
/// The stored form of <see cref="AppearanceSettings"/>. Kept apart from the model so that a value missing from a
/// snapshot of an older build gets the default of the model rather than an empty one: the generated serializer
/// fills init-only properties it does not find with null and zero.
/// </summary>
internal sealed class AppearanceSnapshot
{
    private static readonly AppearanceSettings Defaults = new();

    public string? Language { get; set; }
    public string? ThemeId { get; set; }
    public string? SystemDarkThemeId { get; set; }
    public string? SystemLightThemeId { get; set; }
    public List<ThemeSnapshot>? CustomThemes { get; set; }
    public bool? IsAnimationEnabled { get; set; }
    public int? AnimationSpeed { get; set; }
    public int? InterfaceScale { get; set; }
    public bool? UseCustomTitleBar { get; set; }
    public bool? IsExperimentalEnabled { get; set; }
    public int? ChatMessageLayout { get; set; }
    public bool? GroupOnlineChatUsers { get; set; }
    public bool? HighlightOwnStream { get; set; }
    public int? StatusNoticeStyle { get; set; }

    public static AppearanceSnapshot From(AppearanceSettings settings) => new()
    {
        Language = settings.Language,
        ThemeId = settings.ThemeId,
        SystemDarkThemeId = settings.SystemDarkThemeId,
        SystemLightThemeId = settings.SystemLightThemeId,
        CustomThemes = settings.CustomThemes.Select(theme => new ThemeSnapshot
        {
            Id = theme.Id,
            Name = theme.Name,
            Brightness = (int)theme.Brightness,
            Colors = new Dictionary<string, string>(theme.Colors)
        }).ToList(),
        IsAnimationEnabled = settings.Animations.IsEnabled,
        AnimationSpeed = (int)settings.Animations.Speed,
        InterfaceScale = settings.InterfaceScale,
        UseCustomTitleBar = settings.UseCustomTitleBar,
        IsExperimentalEnabled = settings.IsExperimentalEnabled,
        ChatMessageLayout = (int)settings.ChatMessageLayout,
        GroupOnlineChatUsers = settings.GroupOnlineChatUsers,
        HighlightOwnStream = settings.HighlightOwnStream,
        StatusNoticeStyle = (int)settings.StatusNoticeStyle
    };

    public AppearanceSettings ToSettings() => new()
    {
        Language = Language,
        ThemeId = ThemeId ?? Defaults.ThemeId,
        SystemDarkThemeId = SystemDarkThemeId ?? Defaults.SystemDarkThemeId,
        SystemLightThemeId = SystemLightThemeId ?? Defaults.SystemLightThemeId,
        CustomThemes = (CustomThemes ?? [])
            .Where(theme => theme.Id != null)
            .Select(theme => new ThemeDefinition
            {
                Id = theme.Id!,
                Name = theme.Name ?? "",
                Brightness = (ThemeBrightness)(theme.Brightness ?? 0),
                Colors = theme.Colors ?? new Dictionary<string, string>()
            })
            .ToList(),
        Animations = new AnimationSettings
        {
            IsEnabled = IsAnimationEnabled ?? Defaults.Animations.IsEnabled,
            Speed = AnimationSpeed is { } speed ? (AnimationSpeed)speed : Defaults.Animations.Speed
        },
        InterfaceScale = InterfaceScale ?? Defaults.InterfaceScale,
        UseCustomTitleBar = UseCustomTitleBar ?? Defaults.UseCustomTitleBar,
        IsExperimentalEnabled = IsExperimentalEnabled ?? Defaults.IsExperimentalEnabled,
        ChatMessageLayout = ChatMessageLayout is { } layout ? (ChatMessageLayout)layout : Defaults.ChatMessageLayout,
        GroupOnlineChatUsers = GroupOnlineChatUsers ?? Defaults.GroupOnlineChatUsers,
        HighlightOwnStream = HighlightOwnStream ?? Defaults.HighlightOwnStream,
        StatusNoticeStyle = StatusNoticeStyle is { } style
            ? (Client.Core.Settings.StatusNoticeStyle)style
            : Defaults.StatusNoticeStyle
    };
}

internal sealed class ThemeSnapshot
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public int? Brightness { get; set; }
    public Dictionary<string, string>? Colors { get; set; }
}

// Generated serializers: the app is published with NativeAOT, which has no reflection to fall back on
[JsonSerializable(typeof(AppearanceSnapshot))]
internal sealed partial class AppearanceJsonContext : JsonSerializerContext;
