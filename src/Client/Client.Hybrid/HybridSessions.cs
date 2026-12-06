using Client.Application.Coordinator;
using Client.Application.Sessions.Hybrid;
using Client.Core.Sessions.Hybrid;
using Client.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Client.Hybrid;

/// <summary>
/// Joins hybrid sessions over any connection to a coordinator; registered by <c>AddFlowRateHybrid</c>. A host on
/// <see cref="FlowRateClient"/> takes <c>client.JoinHybridSessionAsync</c> instead, which also ends the session when
/// the client stops.
/// </summary>
public sealed class HybridSessions
{
    private readonly HybridMedia _media;
    private readonly FlowRateHybridOptions _options;
    private readonly ILoggerFactory _loggers;

    internal HybridSessions(HybridMedia media, FlowRateHybridOptions options, ILoggerFactory loggers)
    {
        _media = media;
        _options = options;
        _loggers = loggers;
    }

    /// <summary>
    /// Loads libwebrtc and the media engine now rather than at the first join, so that a host that cannot have them
    /// learns it at its start.
    /// </summary>
    /// <exception cref="InvalidOperationException">They cannot be loaded here; the message tells why.</exception>
    public void LoadMedia() => _ = _media.Transports;

    /// <summary>
    /// Joins the session and starts its transport. Returns once the server let us in, without waiting for the
    /// transport: <see cref="HybridSessionConnection.WaitUntilReadyAsync"/> does, and what is asked meanwhile
    /// waits for it.
    /// </summary>
    /// <exception cref="HybridSessionJoinException">The server refused the join.</exception>
    /// <exception cref="InvalidOperationException">The media engine or libwebrtc cannot be loaded here.</exception>
    public async Task<HybridSessionConnection> JoinAsync(ICoordinatorSession coordinator, HybridSessionModel session,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(session);

        var connection = HybridSessionConnection.Create(coordinator, session, _media.Transports, _options.PlaysAudio,
            _loggers);
        await connection.JoinAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    /// <inheritdoc cref="JoinAsync(ICoordinatorSession, HybridSessionModel, CancellationToken)"/>
    /// <param name="sessionId">The id of the session.</param>
    public async Task<HybridSessionConnection> JoinAsync(ICoordinatorSession coordinator, int sessionId,
        CancellationToken cancellationToken = default) =>
        await JoinAsync(coordinator, await FindAsync(coordinator, session => session.Id == sessionId, $"#{sessionId}")
            .ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

    /// <inheritdoc cref="JoinAsync(ICoordinatorSession, HybridSessionModel, CancellationToken)"/>
    /// <param name="name">The name of the session, in any case.</param>
    public async Task<HybridSessionConnection> JoinAsync(ICoordinatorSession coordinator, string name,
        CancellationToken cancellationToken = default) =>
        await JoinAsync(coordinator, await FindAsync(coordinator,
            session => string.Equals(session.Name, name, StringComparison.OrdinalIgnoreCase), $"\"{name}\"")
            .ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

    /// <summary>The hybrid sessions the user may see.</summary>
    public static async Task<IReadOnlyList<HybridSessionModel>> ListAsync(ICoordinatorSession coordinator)
    {
        var (result, (sessions, _)) = await coordinator.GetAllSessions().ConfigureAwait(false);

        if (!result.IsSuccess || sessions == null)
            throw new InvalidOperationException($"The sessions did not load: {result}");

        return sessions.Values.OfType<HybridSessionModel>().Where(session => session.CallId == null).ToList();
    }

    private static async Task<HybridSessionModel> FindAsync(ICoordinatorSession coordinator,
        Func<HybridSessionModel, bool> match, string description)
    {
        var sessions = await ListAsync(coordinator).ConfigureAwait(false);
        return sessions.FirstOrDefault(match) ?? throw new InvalidOperationException(
            $"No hybrid session {description}. There are: " +
            string.Join(", ", sessions.Select(session => $"#{session.Id} \"{session.Name}\"")));
    }
}

public static class FlowRateClientHybridExtensions
{
    /// <summary>
    /// Joins a hybrid session, the kind the client calls "Voice and video", by its name in any case. Ends with
    /// <see cref="HybridSessionCloseReason.ClientStopped"/> when the client stops. Needs <c>AddFlowRateHybrid</c>.
    /// </summary>
    /// <inheritdoc cref="HybridSessions.JoinAsync(ICoordinatorSession, HybridSessionModel, CancellationToken)"/>
    public static Task<HybridSessionConnection> JoinHybridSessionAsync(this FlowRateClient client, string name,
        CancellationToken cancellationToken = default) =>
        JoinAsync(client, (sessions, coordinator) => sessions.JoinAsync(coordinator, name, cancellationToken));

    /// <summary>Joins a hybrid session by its id; see the overload by name.</summary>
    public static Task<HybridSessionConnection> JoinHybridSessionAsync(this FlowRateClient client, int sessionId,
        CancellationToken cancellationToken = default) =>
        JoinAsync(client, (sessions, coordinator) => sessions.JoinAsync(coordinator, sessionId, cancellationToken));

    /// <summary>The hybrid sessions the client may see.</summary>
    public static Task<IReadOnlyList<HybridSessionModel>> GetHybridSessionsAsync(this FlowRateClient client) =>
        HybridSessions.ListAsync(client.Session);

    private static async Task<HybridSessionConnection> JoinAsync(FlowRateClient client,
        Func<HybridSessions, ICoordinatorSession, Task<HybridSessionConnection>> join)
    {
        ArgumentNullException.ThrowIfNull(client);
        var sessions = client.Services?.GetService<HybridSessions>()
                       ?? throw new InvalidOperationException("Hybrid sessions need AddFlowRateHybrid() among the services");

        var connection = await join(sessions, client.Session).ConfigureAwait(false);

        Action<Client.Core.Coordinator.CoordinatorState> stopped = state =>
            _ = connection.CloseAsync(new HybridSessionClosed(HybridSessionCloseReason.ClientStopped));
        client.Stopped += stopped;
        connection.Closed += _ => client.Stopped -= stopped;

        // Stopped in between: told now, as it would have been
        if (FlowRateClient.IsFinal(client.State))
            stopped(client.State);

        return connection;
    }
}
