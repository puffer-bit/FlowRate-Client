using Client.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Client.GStreamer.Hybrid;

/// <summary>How GStreamer is loaded for the hybrid sessions of a host; given to <c>AddGStreamerMedia</c>.</summary>
public sealed class GStreamerMediaOptions
{
    /// <summary>
    /// Load the GStreamer installed on the system rather than the one of the client, from
    /// <c>FlowRate.Client.GStreamer.Runtime.&lt;rid&gt;</c> next to the executable.
    /// </summary>
    public bool UsesInstalledRuntime { get; set; }
}

public static class GStreamerMediaExtensions
{
    /// <summary>
    /// Makes GStreamer the media engine of the hybrid sessions of <c>AddFlowRateHybrid</c>: sound devices and voices
    /// played aloud, screen and camera capture, <see cref="RawVideoInput"/>, and decoded pictures of the screens and
    /// cameras watched. Loaded at the first join, not here.
    /// </summary>
    public static IServiceCollection AddGStreamerMedia(this IServiceCollection services,
        Action<GStreamerMediaOptions>? configure = null)
    {
        var options = new GStreamerMediaOptions();
        configure?.Invoke(options);

        services.TryAddSingleton<IHybridMediaEngine>(provider =>
            new GstHybridMediaEngine(options, provider.GetRequiredService<ILoggerFactory>()));
        return services;
    }
}
