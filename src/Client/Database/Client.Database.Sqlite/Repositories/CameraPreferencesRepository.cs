using Client.Application.Ports.Repositories;
using Client.Core.Media;
using Dapper;

namespace Client.Database.Sqlite.Repositories;

internal sealed class CameraPreferencesRepository(SqliteDatabase database) : ICameraPreferencesRepository
{
    public async Task<CameraPreferences> GetAsync()
    {
        await using var connection = await database.OpenAsync();
        var row = await connection.QueryFirstOrDefaultAsync<CameraPreferencesRow>(
            "SELECT DeviceId, MaxHeight, Framerate, BitrateKbps, LastWasCamera, Codec, IsRtxEnabled FROM CameraPreferences WHERE Id = 1");

        return row == null
            ? new CameraPreferences()
            : new CameraPreferences
            {
                DeviceId = row.DeviceId, MaxHeight = row.MaxHeight, Framerate = row.Framerate,
                BitrateKbps = row.BitrateKbps, LastWasCamera = row.LastWasCamera,
                Codec = VideoCodecs.Parse(row.Codec), IsRtxEnabled = row.IsRtxEnabled
            };
    }

    public async Task SaveAsync(CameraPreferences preferences)
    {
        await using var connection = await database.OpenAsync();
        await connection.ExecuteAsync("""
            INSERT INTO CameraPreferences (Id, DeviceId, MaxHeight, Framerate, BitrateKbps, LastWasCamera,
                Codec, IsRtxEnabled)
            VALUES (1, @DeviceId, @MaxHeight, @Framerate, @BitrateKbps, @LastWasCamera, @Codec, @IsRtxEnabled)
            ON CONFLICT (Id) DO UPDATE SET DeviceId = excluded.DeviceId, MaxHeight = excluded.MaxHeight,
                Framerate = excluded.Framerate, BitrateKbps = excluded.BitrateKbps, LastWasCamera = excluded.LastWasCamera,
                Codec = excluded.Codec, IsRtxEnabled = excluded.IsRtxEnabled
            """, new { preferences.DeviceId, preferences.MaxHeight, preferences.Framerate,
                preferences.BitrateKbps, preferences.LastWasCamera, Codec = preferences.Codec?.ToString(),
                preferences.IsRtxEnabled });
    }
}

internal sealed record CameraPreferencesRow(string? DeviceId, int MaxHeight, int Framerate, int? BitrateKbps,
    bool LastWasCamera, string? Codec, bool IsRtxEnabled);
