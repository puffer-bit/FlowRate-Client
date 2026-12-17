using System;
using System.Runtime.InteropServices.JavaScript;
using System.Threading;
using System.Threading.Tasks;
using Client.Application.Ports;

namespace Client.Browser.Platform.Storage;

/// <summary>
/// The keyring of the page, wwwroot/secrets.js: the secrets encrypted by a key of the page that cannot be read
/// back, in IndexedDB. Unavailable where the page has no WebCrypto, as on a plain http address.
/// </summary>
internal sealed partial class BrowserSecureStorage : ISecureStorage
{
    public const string ModuleName = "flowrate-secrets";

    /// <summary>Where the module is, from the folder of dotnet.js.</summary>
    public const string ModuleUrl = "../secrets.js";

    public static async Task LoadAsync() => await JSHost.ImportAsync(ModuleName, ModuleUrl);

    public bool IsAvailable { get; } = IsSupported();

    public Task SavePassword(string password, string username, CancellationToken cancellationToken = default) =>
        RunAsync(() => SaveAsync(username, password), cancellationToken);

    public Task<string?> LoadPassword(string username, CancellationToken cancellationToken = default) =>
        RunAsync(() => LoadAsync(username), cancellationToken);

    public Task DeletePassword(string username, CancellationToken cancellationToken = default) =>
        RunAsync(() => RemoveAsync(username), cancellationToken);

    public void Dispose()
    {
    }

    private async Task RunAsync(Func<Task> action, CancellationToken cancellationToken)
    {
        await RunAsync(async () =>
        {
            await action();
            return (string?)null;
        }, cancellationToken);
    }

    // A call of IndexedDB cannot be cancelled once it has started: the token is looked at before it only
    private async Task<string?> RunAsync(Func<Task<string?>> action, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsAvailable)
            throw new SecureStorageException(SecureStorageError.StorageUnavailable, "The page has no WebCrypto");

        try
        {
            return await action();
        }
        catch (JSException exception)
        {
            throw new SecureStorageException(SecureStorageError.StorageFailed, exception.Message, exception);
        }
    }

    [JSImport("isAvailable", ModuleName)]
    private static partial bool IsSupported();

    [JSImport("save", ModuleName)]
    private static partial Task SaveAsync(string name, string value);

    [JSImport("load", ModuleName)]
    private static partial Task<string?> LoadAsync(string name);

    [JSImport("remove", ModuleName)]
    private static partial Task RemoveAsync(string name);
}
