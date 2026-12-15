using Client.Application.Ports.Repositories;
using Client.Core.Media;
using Dapper;

namespace Client.Database.Sqlite.Repositories;

internal sealed class EncoderRunsRepository(SqliteDatabase database) : IEncoderRunsRepository
{
    public async Task<IReadOnlyList<EncoderRun>> GetAsync()
    {
        await using var connection = await database.OpenAsync();
        var rows = await connection.QueryAsync<EncoderRunRow>(
            "SELECT Encoder, Height, Framerate, MissedShare FROM EncoderRuns");

        return rows.Select(row => new EncoderRun(row.Encoder, row.Height, row.Framerate, row.MissedShare)).ToList();
    }

    public async Task SaveAsync(EncoderRun run)
    {
        await using var connection = await database.OpenAsync();
        await connection.ExecuteAsync("""
            INSERT INTO EncoderRuns (Encoder, Height, Framerate, MissedShare)
            VALUES (@Encoder, @Height, @Framerate, @MissedShare)
            ON CONFLICT (Encoder, Height, Framerate) DO UPDATE SET MissedShare = excluded.MissedShare
            """, new { run.Encoder, run.Height, run.Framerate, run.MissedShare });
    }
}

internal sealed record EncoderRunRow(string Encoder, int Height, int Framerate, double MissedShare);
