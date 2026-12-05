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
    private int _hasWarned;

    internal FlowRateClientFactory(IServiceProvider services, SavedDevices devices, ILoggerFactory loggers)
    {
        _services = services;
        _devices = devices;
        _loggers = loggers;
        _logger = loggers.CreateLogger<FlowRateClientFactory>();
    }

    /// <summary>A client for the server, not connected yet; each has a connection of its own.</summary>
    public Task<FlowRateClient> CreateAsync(FlowRateServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        if (_services.GetService<ISecretVault>() is InMemorySecretVault && Interlocked.Exchange(ref _hasWarned, 1) == 0)
            LogStateInMemory();

        var session = ActivatorUtilities.CreateInstance<CoordinatorSession>(_services);
        // No chat views here to sync themselves: what changes while away comes through the events after a reconnect
        session.CatchesUpMissedMessages = true;
        return Task.FromResult(new FlowRateClient(server, session, _devices,
            _loggers.CreateLogger<FlowRateClient>(), _services));
    }

    [LoggerMessage(LogLevel.Warning,
        "The state of the host is kept in memory: after a restart it logs in from scratch, as a new device of the account. Set StateDirectory to keep it")]
    private partial void LogStateInMemory();
}
