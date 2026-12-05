using System.Collections.Concurrent;
using Client.Application.Ports;

namespace Client.Hosting.Storage;

/// <summary>
/// Secrets kept in memory only, gone with the process: the default of <c>AddFlowRateClient</c> without
/// <see cref="FlowRateClientOptions.StateDirectory"/>. A host that restarts with it logs in from scratch each time.
/// </summary>
public sealed class InMemorySecretVault : ISecretVault
{
    private readonly ConcurrentDictionary<string, string> _secrets = new();

    public bool IsProtected => true;

    public Task SaveAsync(string name, string value, CancellationToken cancellationToken = default)
    {
        _secrets[name] = value;
        return Task.CompletedTask;
    }

    public Task<string?> LoadAsync(string name, CancellationToken cancellationToken = default) =>
        Task.FromResult(_secrets.TryGetValue(name, out var value) ? value : null);

    public Task DeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        _secrets.TryRemove(name, out _);
        return Task.CompletedTask;
    }
}
