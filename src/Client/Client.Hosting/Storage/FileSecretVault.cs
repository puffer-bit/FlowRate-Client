using Client.Application.Ports;

namespace Client.Hosting.Storage;

/// <summary>
/// Secrets in <c>secrets.json</c> of a folder, readable by its owner only: the device of the host and its key. Whoever
/// reads the file may log in as the account, so the folder must stay private, such as a volume of the container.
/// </summary>
public sealed class FileSecretVault : ISecretVault
{
    public const string FileName = "secrets.json";

    private readonly string _path;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private Dictionary<string, string>? _secrets;

    public FileSecretVault(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _path = Path.Combine(Path.GetFullPath(directory), FileName);
    }

    public bool IsProtected => false;

    public async Task SaveAsync(string name, string value, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var secrets = await LoadFileAsync(cancellationToken);
            if (secrets.TryGetValue(name, out var saved) && saved == value)
                return;

            secrets[name] = value;
            await PersistAsync(secrets, cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<string?> LoadAsync(string name, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            return (await LoadFileAsync(cancellationToken)).GetValueOrDefault(name);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task DeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var secrets = await LoadFileAsync(cancellationToken);
            if (secrets.Remove(name))
                await PersistAsync(secrets, cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task PersistAsync(Dictionary<string, string> secrets, CancellationToken cancellationToken)
    {
        try
        {
            await StateFile.SaveAsync(_path, secrets, StateJsonContext.Default.DictionaryStringString,
                cancellationToken);
        }
        catch
        {
            // What is in memory went past the file: read the file again next time
            _secrets = null;
            throw;
        }
    }

    // Read once: the host is the only writer of its folder
    private async Task<Dictionary<string, string>> LoadFileAsync(CancellationToken cancellationToken) =>
        _secrets ??= await StateFile.LoadAsync(_path, StateJsonContext.Default.DictionaryStringString,
            cancellationToken) ?? [];
}
