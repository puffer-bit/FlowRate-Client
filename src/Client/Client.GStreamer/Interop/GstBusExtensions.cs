using Gst;

namespace Client.GStreamer.Interop;

/// <summary>How <see cref="GstBusExtensions.WaitFor"/> ended.</summary>
/// <param name="IsReached">The awaited message came; false for a failure and for the timeout.</param>
/// <param name="Failure">The error the pipeline posted instead.</param>
public readonly record struct GstWaitResult(bool IsReached, GstFailure? Failure);

/// <summary>
/// Reads the bus of a pipeline on the thread that runs it. A pipeline nobody waits for has a
/// <see cref="GstBusWatcher"/> instead.
/// </summary>
public static class GstBusExtensions
{
    // How soon a cancellation is noticed
    private static readonly ClockTime PollTimeout = ClockTime.FromNanoseconds(100_000_000);

    /// <summary>
    /// The first error on the bus, without waiting: the reason of a pipeline that did not start. Stopping
    /// the pipeline clears its bus, so it is read before.
    /// </summary>
    public static GstFailure? TakeError(this Bus bus)
    {
        using var message = bus.PopFiltered(MessageType.Error);

        return message == null ? null : GstFailure.From(message);
    }

    /// <summary>Waits for a message of <paramref name="types"/> or an error, whichever comes first.</summary>
    /// <param name="check">
    /// Called on every turn, several times a second; throws to end the wait, as for a failure in a
    /// callback of the pipeline, which does not reach the bus.
    /// </param>
    /// <param name="timeout">Null to wait for as long as it takes.</param>
    /// <exception cref="OperationCanceledException">It was cancelled.</exception>
    public static GstWaitResult WaitFor(this Bus bus, MessageType types, CancellationToken cancellationToken,
        Action? check = null, TimeSpan? timeout = null)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            check?.Invoke();

            if (System.Diagnostics.Stopwatch.GetElapsedTime(started) > timeout)
                return default;

            using var message = bus.TimedPopFiltered(PollTimeout, types | MessageType.Error);

            if (message != null)
                return message.Type == MessageType.Error
                    ? new GstWaitResult(false, GstFailure.From(message))
                    : new GstWaitResult(true, null);
        }
    }
}
