namespace Client.Application.Events;

/// <summary>
/// Handles events of type <typeparamref name="TEvent"/> published to an <see cref="EventBus"/>.
/// A class can implement this interface several times to handle several event types.
/// </summary>
public interface IEventHandler<in TEvent>
{
    ValueTask HandleAsync(TEvent evt, CancellationToken ct);
}
