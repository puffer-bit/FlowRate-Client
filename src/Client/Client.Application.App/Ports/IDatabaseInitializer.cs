
namespace Client.Application.Ports;

public interface IDatabaseInitializer
{
    Task<DatabaseState> VerifyDatabaseAsync();

    /// <summary>
    /// The schema version this build brings the database to, its latest migration. A build that knows fewer
    /// migrations cannot open the database once it is there.
    /// </summary>
    int SchemaVersion { get; }

    /// <summary>
    /// Moves the database file aside, for a database this build cannot open; the next
    /// <see cref="VerifyDatabaseAsync"/> creates a new one. Nothing is deleted.
    /// </summary>
    /// <returns>Where the old file is now.</returns>
    string ResetDatabase();
}
