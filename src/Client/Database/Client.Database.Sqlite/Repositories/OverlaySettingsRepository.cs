using Client.Application.Ports.Repositories;
using Client.Core.Settings;
using Dapper;

namespace Client.Database.Sqlite.Repositories;

internal sealed class OverlaySettingsRepository(SqliteDatabase database) : IOverlaySettingsRepository
{
    public async Task<OverlaySettings> GetAsync()
    {
        await using var connection = await database.OpenAsync();

        var row = await connection.QueryFirstOrDefaultAsync<OverlaySettingsRow>("""
            SELECT IsEnabled, ShowsMembers, MembersCorner, ShowsNotifications, NotificationsCorner, Scale
            FROM OverlaySettings WHERE Id = 1
            """);

        if (row == null)
            return new OverlaySettings();

        return new OverlaySettings
        {
            IsEnabled = row.IsEnabled,
            ShowsMembers = row.ShowsMembers,
            MembersCorner = (OverlayCorner)row.MembersCorner,
            ShowsNotifications = row.ShowsNotifications,
            NotificationsCorner = (OverlayCorner)row.NotificationsCorner,
            Scale = row.Scale
        };
    }

    public async Task SaveAsync(OverlaySettings settings)
    {
        await using var connection = await database.OpenAsync();

        await connection.ExecuteAsync("""
            INSERT INTO OverlaySettings (Id, IsEnabled, ShowsMembers, MembersCorner, ShowsNotifications,
                NotificationsCorner, Scale)
            VALUES (1, @IsEnabled, @ShowsMembers, @MembersCorner, @ShowsNotifications, @NotificationsCorner, @Scale)
            ON CONFLICT (Id) DO UPDATE SET
                IsEnabled = excluded.IsEnabled,
                ShowsMembers = excluded.ShowsMembers,
                MembersCorner = excluded.MembersCorner,
                ShowsNotifications = excluded.ShowsNotifications,
                NotificationsCorner = excluded.NotificationsCorner,
                Scale = excluded.Scale
            """, new
            {
                settings.IsEnabled,
                settings.ShowsMembers,
                MembersCorner = (int)settings.MembersCorner,
                settings.ShowsNotifications,
                NotificationsCorner = (int)settings.NotificationsCorner,
                settings.Scale
            });
    }
}

internal sealed record OverlaySettingsRow(bool IsEnabled, bool ShowsMembers, int MembersCorner, bool ShowsNotifications,
    int NotificationsCorner, double Scale);
