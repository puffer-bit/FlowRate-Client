using System.Reflection;
using Client.Api;
using Client.Application.Connectivity;
using Client.Application.Ports;
using Client.Application.Ports.Repositories;
using Client.Application.Security;
using Client.Hosting.Storage;
using Client.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Client.Hosting;

public static class DependencyInjection
{
    /// <summary>
    /// Registers what a host needs to connect: the API with what it tells about itself, the storage of its state
    /// (never a keyring) and <see cref="FlowRateClientFactory"/>. The state goes to files in
    /// <see cref="FlowRateClientOptions.StateDirectory"/>, or to memory without it. Storage of the host's own, an
    /// <see cref="ISecretVault"/>, an <see cref="ITrustedCertificatesRepository"/> or an
    /// <see cref="IDeviceKeyStore"/>, is used in place of these whether registered before or after. The host adds its
    /// logging.
    /// </summary>
    public static IServiceCollection AddFlowRateClient(this IServiceCollection services,
        Action<FlowRateClientOptions>? configure = null)
    {
        var options = new FlowRateClientOptions();
        configure?.Invoke(options);

        services.AddApi(options.Client ?? DescribeMachine(options));
        if (options.StateDirectory is { } directory)
        {
            var path = Path.GetFullPath(directory);
            services.TryAddSingleton<ISecretVault>(_ => new FileSecretVault(path));
            services.TryAddSingleton<ITrustedCertificatesRepository>(_ => new FileTrustedCertificates(path));
        }
        else
        {
            services.TryAddSingleton<ISecretVault, InMemorySecretVault>();
            services.TryAddSingleton<ITrustedCertificatesRepository, InMemoryTrustedCertificates>();
        }

        services.TryAddSingleton<IDeviceKeyStore, VaultDeviceKeyStore>();
        // A changed network or a wake from sleep reconnects at once, not on the next heartbeat
        services.TryAddSingleton<IConnectivityMonitor, SystemConnectivityMonitor>();
        services.TryAddSingleton<SavedDevices>();
        services.TryAddSingleton(provider => new FlowRateClientFactory(provider,
            provider.GetRequiredService<SavedDevices>(), provider.GetRequiredService<ILoggerFactory>()));
        return services;
    }

    private static ClientInfo DescribeMachine(FlowRateClientOptions options) =>
        new(options.DeviceName ?? Environment.MachineName, DevicePlatform.Name,
            options.AppVersion ?? EntryAssemblyVersion(), DevicePlatform.OsVersion, DevicePlatform.Architecture);

    private static string EntryAssemblyVersion() =>
        Assembly.GetEntryAssembly()?.GetName().Version is { } version
            ? $"{version.Major}.{version.Minor}.{version.Build}"
            : "0.0.0";
}
