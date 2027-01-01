using Client.Application.Ports.Repositories;
using Dapper;

namespace Client.Database.Sqlite.Repositories;

internal sealed class ScreenDrawingRepository(SqliteDatabase database) : IScreenDrawingRepository
{
    public async Task<bool> CanViewersDrawAsync()
    {
        await using var connection = await database.OpenAsync();

        return await connection.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM ScreenDrawingSettings WHERE Id = 1 AND CanViewersDraw = 1") > 0;
    }

    public async Task SetCanViewersDrawAsync(bool canDraw)
    {
        await using var connection = await database.OpenAsync();

        await connection.ExecuteAsync("""
            INSERT INTO ScreenDrawingSettings (Id, CanViewersDraw) VALUES (1, @canDraw)
            ON CONFLICT (Id) DO UPDATE SET CanViewersDraw = excluded.CanViewersDraw
            """, new { canDraw });
    }

    public async Task<IReadOnlyCollection<int>> GetForbiddenAsync(string coordinatorInstanceId, int accountUserId)
    {
        await using var connection = await database.OpenAsync();

        return (await connection.QueryAsync<int>("""
            SELECT UserId FROM ScreenDrawingBans
            WHERE CoordinatorInstanceId = @coordinatorInstanceId AND AccountUserId = @accountUserId
            """, new { coordinatorInstanceId, accountUserId })).ToArray();
    }

    public async Task SetForbiddenAsync(string coordinatorInstanceId, int accountUserId, int userId, bool isForbidden)
    {
        await using var connection = await database.OpenAsync();

        if (isForbidden)
            await connection.ExecuteAsync("""
                INSERT OR IGNORE INTO ScreenDrawingBans (CoordinatorInstanceId, AccountUserId, UserId)
                VALUES (@coordinatorInstanceId, @accountUserId, @userId)
                """, new { coordinatorInstanceId, accountUserId, userId });
        else
            await connection.ExecuteAsync("""
                DELETE FROM ScreenDrawingBans
                WHERE CoordinatorInstanceId = @coordinatorInstanceId AND AccountUserId = @accountUserId AND UserId = @userId
                """, new { coordinatorInstanceId, accountUserId, userId });
    }
}
