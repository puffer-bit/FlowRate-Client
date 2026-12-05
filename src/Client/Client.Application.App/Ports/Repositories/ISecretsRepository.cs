namespace Client.Application.Ports;

/// <summary>The table of the local database secrets fall back to when the system has no keyring.</summary>
public interface ISecretsRepository
{
    Task SaveAsync(string name, string value);
    Task<string?> LoadAsync(string name);
    Task DeleteAsync(string name);

    /// <summary>The database file is encrypted with a password.</summary>
    Task<bool> IsDatabaseEncryptedAsync();
}
