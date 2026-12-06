using Client.Application.Ports.Repositories;
using Client.Core.Settings;
using Dapper;

namespace Client.Database.Sqlite.Repositories;

internal sealed class AttenuationSettingsRepository : IAttenuationSettingsRepository
{
    // Process names hold no line breaks, unlike commas or spaces
    private const char ExcludedAppsSeparator = '\n';

    private readonly SqliteDatabase _database;

    public AttenuationSettingsRepository(SqliteDatabase database)
    {
        _database = database;
    }

    public async Task<AttenuationSettings> GetAsync()
    {
        await using var connection = await _database.OpenAsync();

        var row = await connection.QueryFirstOrDefaultAsync<AttenuationSettingsRow>("""
            SELECT MediaWhenISpeak, MediaWhenISpeakAmount, MediaWhenOthersSpeak, MediaWhenOthersSpeakAmount,
                   UiSoundsWhenISpeak, UiSoundsWhenISpeakAmount, UiSoundsWhenOthersSpeak, UiSoundsWhenOthersSpeakAmount,
                   SystemWhenISpeak, SystemWhenISpeakAmount, SystemWhenOthersSpeak, SystemWhenOthersSpeakAmount,
                   ExcludedApps
            FROM AttenuationSettings WHERE Id = 1
            """);

        if (row == null)
            return new AttenuationSettings();

        return new AttenuationSettings
        {
            Media = Group(row.MediaWhenISpeak, row.MediaWhenISpeakAmount,
                row.MediaWhenOthersSpeak, row.MediaWhenOthersSpeakAmount),
            UiSounds = Group(row.UiSoundsWhenISpeak, row.UiSoundsWhenISpeakAmount,
                row.UiSoundsWhenOthersSpeak, row.UiSoundsWhenOthersSpeakAmount),
            System = Group(row.SystemWhenISpeak, row.SystemWhenISpeakAmount,
                row.SystemWhenOthersSpeak, row.SystemWhenOthersSpeakAmount),
            ExcludedApps = SplitApps(row.ExcludedApps)
        };
    }

    public async Task SaveAsync(AttenuationSettings settings)
    {
        await using var connection = await _database.OpenAsync();

        await connection.ExecuteAsync("""
            INSERT INTO AttenuationSettings (Id,
                MediaWhenISpeak, MediaWhenISpeakAmount, MediaWhenOthersSpeak, MediaWhenOthersSpeakAmount,
                UiSoundsWhenISpeak, UiSoundsWhenISpeakAmount, UiSoundsWhenOthersSpeak, UiSoundsWhenOthersSpeakAmount,
                SystemWhenISpeak, SystemWhenISpeakAmount, SystemWhenOthersSpeak, SystemWhenOthersSpeakAmount,
                ExcludedApps)
            VALUES (1,
                @MediaWhenISpeak, @MediaWhenISpeakAmount, @MediaWhenOthersSpeak, @MediaWhenOthersSpeakAmount,
                @UiSoundsWhenISpeak, @UiSoundsWhenISpeakAmount, @UiSoundsWhenOthersSpeak, @UiSoundsWhenOthersSpeakAmount,
                @SystemWhenISpeak, @SystemWhenISpeakAmount, @SystemWhenOthersSpeak, @SystemWhenOthersSpeakAmount,
                @ExcludedApps)
            ON CONFLICT (Id) DO UPDATE SET
                MediaWhenISpeak = excluded.MediaWhenISpeak,
                MediaWhenISpeakAmount = excluded.MediaWhenISpeakAmount,
                MediaWhenOthersSpeak = excluded.MediaWhenOthersSpeak,
                MediaWhenOthersSpeakAmount = excluded.MediaWhenOthersSpeakAmount,
                UiSoundsWhenISpeak = excluded.UiSoundsWhenISpeak,
                UiSoundsWhenISpeakAmount = excluded.UiSoundsWhenISpeakAmount,
                UiSoundsWhenOthersSpeak = excluded.UiSoundsWhenOthersSpeak,
                UiSoundsWhenOthersSpeakAmount = excluded.UiSoundsWhenOthersSpeakAmount,
                SystemWhenISpeak = excluded.SystemWhenISpeak,
                SystemWhenISpeakAmount = excluded.SystemWhenISpeakAmount,
                SystemWhenOthersSpeak = excluded.SystemWhenOthersSpeak,
                SystemWhenOthersSpeakAmount = excluded.SystemWhenOthersSpeakAmount,
                ExcludedApps = excluded.ExcludedApps
            """, new
            {
                MediaWhenISpeak = settings.Media.WhenISpeak,
                MediaWhenISpeakAmount = Clamp(settings.Media.WhenISpeakAmount),
                MediaWhenOthersSpeak = settings.Media.WhenOthersSpeak,
                MediaWhenOthersSpeakAmount = Clamp(settings.Media.WhenOthersSpeakAmount),
                UiSoundsWhenISpeak = settings.UiSounds.WhenISpeak,
                UiSoundsWhenISpeakAmount = Clamp(settings.UiSounds.WhenISpeakAmount),
                UiSoundsWhenOthersSpeak = settings.UiSounds.WhenOthersSpeak,
                UiSoundsWhenOthersSpeakAmount = Clamp(settings.UiSounds.WhenOthersSpeakAmount),
                SystemWhenISpeak = settings.System.WhenISpeak,
                SystemWhenISpeakAmount = Clamp(settings.System.WhenISpeakAmount),
                SystemWhenOthersSpeak = settings.System.WhenOthersSpeak,
                SystemWhenOthersSpeakAmount = Clamp(settings.System.WhenOthersSpeakAmount),
                ExcludedApps = JoinApps(settings.ExcludedApps)
            });
    }

    private static AttenuationGroup Group(bool whenISpeak, double whenISpeakAmount, bool whenOthersSpeak,
        double whenOthersSpeakAmount) => new()
    {
        WhenISpeak = whenISpeak,
        WhenISpeakAmount = Clamp(whenISpeakAmount),
        WhenOthersSpeak = whenOthersSpeak,
        WhenOthersSpeakAmount = Clamp(whenOthersSpeakAmount)
    };

    private static double Clamp(double amount) =>
        double.IsFinite(amount) ? Math.Clamp(amount, 0, 1) : AttenuationSettings.DefaultAmount;

    private static string[] SplitApps(string apps) =>
        apps.Split(ExcludedAppsSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string JoinApps(IReadOnlyList<string> apps) =>
        string.Join(ExcludedAppsSeparator, apps
            .Select(app => app.Trim())
            .Where(app => app.Length > 0 && !app.Contains(ExcludedAppsSeparator))
            .Distinct(StringComparer.OrdinalIgnoreCase));
}

internal sealed record AttenuationSettingsRow(
    bool MediaWhenISpeak, double MediaWhenISpeakAmount, bool MediaWhenOthersSpeak, double MediaWhenOthersSpeakAmount,
    bool UiSoundsWhenISpeak, double UiSoundsWhenISpeakAmount, bool UiSoundsWhenOthersSpeak,
    double UiSoundsWhenOthersSpeakAmount,
    bool SystemWhenISpeak, double SystemWhenISpeakAmount, bool SystemWhenOthersSpeak, double SystemWhenOthersSpeakAmount,
    string ExcludedApps);
