namespace Client.Application.Ports;

/// <summary>
/// Where the client keeps its secrets: the server passwords, device keys of software key stores and unsaved recovery
/// phrases. A host keeps them in memory, in its state folder or in storage of its own; the desktop client in the
/// system keyring, or in its database without one.
/// </summary>
public interface ISecretVault
{
    /// <summary>Secrets reach neither a copy of the data folder nor other users: a keyring, or encrypted storage.</summary>
    bool IsProtected { get; }

    Task SaveAsync(string name, string value, CancellationToken cancellationToken = default);
    Task<string?> LoadAsync(string name, CancellationToken cancellationToken = default);
    Task DeleteAsync(string name, CancellationToken cancellationToken = default);
}
