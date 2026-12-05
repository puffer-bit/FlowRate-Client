using System.Reflection;
using Client.Api;
using Client.Application.Ports;
using Client.Application.Security;
using Client.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Client.Hosting;

public static class DependencyInjection
{
    /// <summary>
    /// Registers what a host needs to connect: the API with what it tells about itself, the secrets and the keys of
    /// the devices in its storage (never in a keyring), and <see cref="FlowRateClientFactory"/>. The host adds the
    /// storage itself, such as <c>AddSqliteDatabase(dataDirectory)</c>, and its logging. A secret vault or a key
    /// store registered before is kept.
    /// </summary>
    public static IServiceCollection AddFlowRateClient(this IServiceCollection services,
        Action<FlowRateClientOptions>? configure = null)
    {
        var options = new FlowRateClientOptions();
        configure?.Invoke(options);

        services.AddApi(options.Client ?? DescribeMachine(options));
        services.TryAddSingleton<ISecretVault, DatabaseSecretVault>();
        services.TryAddSingleton<IDeviceKeyStore, VaultDeviceKeyStore>();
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
