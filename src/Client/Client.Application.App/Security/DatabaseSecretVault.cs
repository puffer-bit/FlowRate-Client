using Client.Application.Ports;

namespace Client.Application.Security;

/// <summary>
/// Keeps secrets in the local database only, never in a keyring: for a host with nobody to answer the keyring, such
/// as a bot in a container. Whoever reads the database reads the secrets, so its folder must be private, or the
/// database encrypted.
/// </summary>
public sealed class DatabaseSecretVault(ISecretsRepository secrets) : ISecretVault
{
    public bool IsProtected => false;

    public Task SaveAsync(string name, string value, CancellationToken cancellationToken = default) =>
        secrets.SaveAsync(name, value);

    public Task<string?> LoadAsync(string name, CancellationToken cancellationToken = default) =>
        secrets.LoadAsync(name);

    public Task DeleteAsync(string name, CancellationToken cancellationToken = default) =>
        secrets.DeleteAsync(name);
}
