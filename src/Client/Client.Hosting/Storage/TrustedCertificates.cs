using Client.Application.Ports.Repositories;
using Client.Core.Coordinator;

namespace Client.Hosting.Storage;

/// <summary>
/// Certificates trusted in memory only, gone with the process: the default of <c>AddFlowRateClient</c> without
/// <see cref="FlowRateClientOptions.StateDirectory"/>. Trust on first use then trusts whatever the server shows after
/// each restart.
/// </summary>
public sealed class InMemoryTrustedCertificates() : TrustedCertificates(null);

/// <summary>
/// Certificates trusted in <c>certificates.json</c> of a folder, readable by its owner only: trust on first use keeps
/// refusing a changed certificate after a restart.
/// </summary>
public sealed class FileTrustedCertificates(string directory) : TrustedCertificates(PathIn(directory))
{
    public const string FileName = "certificates.json";

    private static string PathIn(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        return Path.Combine(Path.GetFullPath(directory), FileName);
    }
}

/// <summary>One certificate per address and port, the host name compared without case, as in the desktop client.</summary>
public abstract class TrustedCertificates : ITrustedCertificatesRepository
{
    private readonly string? _path;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private List<ServerCertificateModel>? _certificates;

    private protected TrustedCertificates(string? path)
    {
        _path = path;
    }

    public async Task<ServerCertificateModel?> GetAsync(string host, int port)
    {
        await _lock.WaitAsync();
        try
        {
            var key = NormalizeHost(host);
            return (await LoadAsync()).Find(certificate => certificate.Host == key && certificate.Port == port);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<IReadOnlyList<ServerCertificateModel>> GetAllAsync()
    {
        await _lock.WaitAsync();
        try
        {
            return (await LoadAsync()).OrderBy(certificate => certificate.Host, StringComparer.Ordinal)
                .ThenBy(certificate => certificate.Port).ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SaveAsync(ServerCertificateModel certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);

        await _lock.WaitAsync();
        try
        {
            var certificates = await LoadAsync();
            var normalized = certificate with
            {
                Host = NormalizeHost(certificate.Host), Fingerprint = certificate.Fingerprint.ToUpperInvariant()
            };
            certificates.RemoveAll(saved => saved.Host == normalized.Host && saved.Port == normalized.Port);
            certificates.Add(normalized);
            await PersistAsync(certificates);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task BindCoordinatorAsync(string host, int port, string coordinatorId)
    {
        await _lock.WaitAsync();
        try
        {
            var certificates = await LoadAsync();
            var key = NormalizeHost(host);
            var index = certificates.FindIndex(saved => saved.Host == key && saved.Port == port);
            if (index < 0 || certificates[index].CoordinatorId == coordinatorId)
                return;

            certificates[index] = certificates[index] with { CoordinatorId = coordinatorId };
            await PersistAsync(certificates);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task RemoveAsync(string host, int port)
    {
        await _lock.WaitAsync();
        try
        {
            var certificates = await LoadAsync();
            var key = NormalizeHost(host);
            if (certificates.RemoveAll(saved => saved.Host == key && saved.Port == port) > 0)
                await PersistAsync(certificates);
        }
        finally
        {
            _lock.Release();
        }
    }

    // Read once: the host is the only writer of its folder
    private async Task<List<ServerCertificateModel>> LoadAsync()
    {
        if (_certificates != null)
            return _certificates;

        _certificates = _path == null
            ? []
            : await StateFile.LoadAsync(_path, StateJsonContext.Default.ListServerCertificateModel,
                CancellationToken.None) ?? [];
        return _certificates;
    }

    private async Task PersistAsync(List<ServerCertificateModel> certificates)
    {
        if (_path == null)
            return;

        try
        {
            await StateFile.SaveAsync(_path, certificates, StateJsonContext.Default.ListServerCertificateModel,
                CancellationToken.None);
        }
        catch
        {
            // What is in memory went past the file: read the file again next time
            _certificates = null;
            throw;
        }
    }

    private static string NormalizeHost(string host) => host.Trim().ToLowerInvariant();
}
