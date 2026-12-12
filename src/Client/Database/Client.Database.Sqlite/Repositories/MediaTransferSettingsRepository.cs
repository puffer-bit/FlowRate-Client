using Client.Application.Ports.Repositories;
using Client.Core.Settings;
using Dapper;

namespace Client.Database.Sqlite.Repositories;

internal sealed class MediaTransferSettingsRepository(SqliteDatabase database) : IMediaTransferSettingsRepository
{
    public async Task<MediaTransferSettings> GetAsync()
    {
        await using var connection = await database.OpenAsync();
        var row = await connection.QueryFirstOrDefaultAsync<MediaTransferSettingsRow>("""
            SELECT IsVideoNackEnabled, IsAudioNackEnabled, VideoBufferMs, VoiceBufferMs, KeyFrameRequestDelayMs,
                IsFecEnabled, IsVoiceDtxEnabled
            FROM MediaTransferSettings WHERE Id = 1
            """);

        return row == null
            ? new MediaTransferSettings()
            : new MediaTransferSettings
            {
                IsVideoNackEnabled = row.IsVideoNackEnabled, IsAudioNackEnabled = row.IsAudioNackEnabled,
                VideoBufferMs = row.VideoBufferMs, VoiceBufferMs = row.VoiceBufferMs,
                KeyFrameRequestDelayMs = row.KeyFrameRequestDelayMs,
                IsFecEnabled = row.IsFecEnabled, IsVoiceDtxEnabled = row.IsVoiceDtxEnabled
            }.Normalize();
    }

    public async Task SaveAsync(MediaTransferSettings settings)
    {
        await using var connection = await database.OpenAsync();
        await connection.ExecuteAsync("""
            INSERT INTO MediaTransferSettings (Id, IsVideoNackEnabled, IsAudioNackEnabled, VideoBufferMs, VoiceBufferMs,
                KeyFrameRequestDelayMs, IsFecEnabled, IsVoiceDtxEnabled)
            VALUES (1, @IsVideoNackEnabled, @IsAudioNackEnabled, @VideoBufferMs, @VoiceBufferMs,
                @KeyFrameRequestDelayMs, @IsFecEnabled, @IsVoiceDtxEnabled)
            ON CONFLICT (Id) DO UPDATE SET IsVideoNackEnabled = excluded.IsVideoNackEnabled,
                IsAudioNackEnabled = excluded.IsAudioNackEnabled, VideoBufferMs = excluded.VideoBufferMs,
                VoiceBufferMs = excluded.VoiceBufferMs, KeyFrameRequestDelayMs = excluded.KeyFrameRequestDelayMs,
                IsFecEnabled = excluded.IsFecEnabled, IsVoiceDtxEnabled = excluded.IsVoiceDtxEnabled
            """, new { settings.IsVideoNackEnabled, settings.IsAudioNackEnabled, settings.VideoBufferMs,
                settings.VoiceBufferMs, settings.KeyFrameRequestDelayMs, settings.IsFecEnabled,
                settings.IsVoiceDtxEnabled });
    }
}

internal sealed record MediaTransferSettingsRow(bool IsVideoNackEnabled, bool IsAudioNackEnabled, int VideoBufferMs,
    int VoiceBufferMs, int KeyFrameRequestDelayMs, bool IsFecEnabled, bool IsVoiceDtxEnabled);
