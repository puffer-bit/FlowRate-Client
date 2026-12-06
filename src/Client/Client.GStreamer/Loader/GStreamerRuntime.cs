using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Client.GStreamer.Loader;

/// <summary>
/// Loads GStreamer once for the process: finds the runtime, the one of the client next to the executable or the one
/// installed on the system, and initializes it. Every media call of this package needs it loaded; the players and
/// <c>AddGStreamerMedia</c> load it themselves, a host calls <see cref="Load"/> to choose the runtime or to learn
/// at its start that there is none.
/// </summary>
public static class GStreamerRuntime
{
    private static readonly Lock Gate = new();
    private static bool? _isLoaded;

    /// <summary>Whether GStreamer is loaded.</summary>
    public static bool IsLoaded
    {
        get
        {
            lock (Gate)
                return _isLoaded == true;
        }
    }

    /// <summary>Why it could not be loaded, after a <see cref="Load"/> that failed.</summary>
    public static string? Failure { get; private set; }

    /// <summary>
    /// Loads GStreamer, once: later calls, from any thread, return what the first one did, whatever they ask.
    /// </summary>
    /// <param name="useInstalledRuntime">
    /// Take the GStreamer installed on the system rather than <c>FlowRate.Client.GStreamer.Runtime.&lt;rid&gt;</c>.
    /// </param>
    /// <returns>Whether it is loaded; <see cref="Failure"/> tells why not.</returns>
    public static bool Load(ILogger? logger = null, bool useInstalledRuntime = false)
    {
        lock (Gate)
        {
            if (_isLoaded is { } loaded)
                return loaded;

            // The first registration wins: a host that registered the runtime itself keeps its choice
            GstNativeLibraryResolver.Register(useInstalledRuntime);

            // Loaded by the host through GstLoader already
            if (GstLoader.Options != null ||
                GstLoader.LoadGstreamer(logger ?? NullLogger.Instance))
            {
                _isLoaded = true;
                return true;
            }

            _isLoaded = false;
            Failure = GstLoader.Options != null
                ? "GStreamer was loaded, but its runtime lacks elements the client needs; see the log"
                : GstNativeLibraryResolver.UsesInstalledRuntime
                    ? "GStreamer is not installed on the system, or cannot be loaded"
                    : "GStreamer cannot be loaded: reference FlowRate.Client.GStreamer.Runtime.<rid> for this " +
                      "platform, or load the installed one with GStreamerRuntime.Load(useInstalledRuntime: true)";
            return false;
        }
    }

    /// <summary>Loads GStreamer if it is not, for a media call that needs it.</summary>
    /// <exception cref="InvalidOperationException">It cannot be loaded; the message tells why.</exception>
    internal static void EnsureLoaded()
    {
        if (!Load())
            throw new InvalidOperationException(Failure);
    }
}
