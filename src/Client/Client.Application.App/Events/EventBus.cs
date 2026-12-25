using System.Collections.Concurrent;

namespace Client.Application.Events;

/// <summary>
/// Delivers events to handlers one at a time, in the order the handlers were passed to the constructor.
/// Each handler is awaited before the next one runs. If a handler throws, the error is reported
/// and the remaining handlers still get the event.
/// </summary>
/// <remarks>
/// <para>
/// The list of handlers can't change after construction. Create one bus per scope (for example, per session)
/// and drop it together with that scope, so there's nothing to unsubscribe.
/// </para>
/// <para>
/// Handlers are matched by the type the event is published as. A handler for a base type
/// also receives derived events, e.g. <c>IEventHandler&lt;PeerLeftEvent&gt;</c> gets <c>PeerKickedEvent</c>.
/// </para>
/// <para>The bus doesn't switch threads: handlers run on the thread that calls <see cref="PublishAsync{TEvent}"/>.</para>
/// </remarks>
public sealed class EventBus
{
    private readonly IReadOnlyList<object> _handlers;
    private readonly Action<Exception, Type, object> _onError;

    // Looking handlers up by type on every publish would be wasteful, so the result is cached per event type
    private readonly ConcurrentDictionary<Type, object[]> _handlersByType = new();

    /// <param name="handlers">Objects that implement <see cref="IEventHandler{TEvent}"/> for one or more event types.</param>
    /// <param name="onError">Called when a handler throws, with the exception, the event type and the handler.</param>
    public EventBus(IEnumerable<object> handlers, Action<Exception, Type, object> onError)
    {
        _handlers = handlers.ToArray();
        _onError = onError;
    }

    /// <summary>Sends the event to every handler of <typeparamref name="TEvent"/>.</summary>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="ct"/> was cancelled. Handlers that haven't run yet are skipped.
    /// </exception>
    public async ValueTask PublishAsync<TEvent>(TEvent evt, CancellationToken ct = default)
    {
        foreach (var handler in HandlersOf<TEvent>())
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                await ((IEventHandler<TEvent>)handler).HandleAsync(evt, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Cancellation is not a handler failure, so it stops the whole publish instead of being reported
                throw;
            }
            catch (Exception exception)
            {
                _onError(exception, typeof(TEvent), handler);
            }
        }
    }

    private object[] HandlersOf<TEvent>() =>
        _handlersByType.GetOrAdd(typeof(TEvent), _ => _handlers.OfType<IEventHandler<TEvent>>().Cast<object>().ToArray());
}
