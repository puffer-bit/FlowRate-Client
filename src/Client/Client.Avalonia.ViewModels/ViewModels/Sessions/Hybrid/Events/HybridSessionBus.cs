using System;
using System.Threading;
using System.Threading.Tasks;
using Client.Application.Events;

namespace Client.ViewModels.Sessions.Hybrid.Events;

/// <summary>
/// Lets the parts of a session publish events before the session's <see cref="EventBus"/> exists.
/// The bus needs the parts as its handlers, and the parts need somewhere to publish, so the session creates
/// this first, hands it to the parts, and connects the real bus once all parts are built.
/// </summary>
public sealed class HybridSessionBus
{
    private EventBus? _bus;

    public void Connect(EventBus bus) => _bus = bus;

    /// <summary>Publishes on the calling thread, which for the session is always the UI thread.</summary>
    public ValueTask PublishAsync<TEvent>(TEvent evt, CancellationToken ct = default) =>
        (_bus ?? throw new InvalidOperationException("The session bus is not connected yet.")).PublishAsync(evt, ct);
}
