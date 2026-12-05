using Client.Application.Coordinator;
using Client.Application.Ports;
using Client.Hosting.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Client.Hosting;

/// <summary>Makes a <see cref="FlowRateClient"/> per account and server; registered by <c>AddFlowRateClient</c>.</summary>
public sealed partial class FlowRateClientFactory
{
    private readonly IServiceProvider _services;
    private readonly SavedDevices _devices;
    private readonly ILoggerFactory _loggers;
    private readonly ILogger<FlowRateClientFactory> _logger;
    private readonly Lazy<Task> _storage;

    internal FlowRateClientFactory(IServiceProvider services, SavedDevices devices, ILoggerFactory loggers)
    {
        _services = services;
        _devices = devices;
        _loggers = loggers;
        _logger = loggers.CreateLogger<FlowRateClientFactory>();
        _storage = new Lazy<Task>(VerifyStorageAsync);
    }

    /// <summary>
    /// A client for the server, not connected yet; each has a connection of its own. The storage is checked on the
    /// first call.
    /// </summary>
    /// <exception cref="InvalidOperationException">The storage of the host cannot be used.</exception>
    public async Task<FlowRateClient> CreateAsync(FlowRateServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        await _storage.Value;

        var session = ActivatorUtilities.CreateInstance<CoordinatorSession>(_services);
        return new FlowRateClient(server, session, _devices, _loggers.CreateLogger<FlowRateClient>());
    }

    private async Task VerifyStorageAsync()
    {
        if (_services.GetService<ISecretVault>() is InMemorySecretVault)
            LogStateInMemory();

        // Storage of its own may need no check
        if (_services.GetService<IDatabaseInitializer>() is not { } database)
            return;

        var state = await database.VerifyDatabaseAsync();
        if (state != DatabaseState.NoError)
            throw new InvalidOperationException($"The storage of the host cannot be used: {state}");
    }

    [LoggerMessage(LogLevel.Warning,
        "The state of the host is kept in memory: after a restart it logs in from scratch, as a new device of the account. Set StateDirectory to keep it")]
    private partial void LogStateInMemory();
}
