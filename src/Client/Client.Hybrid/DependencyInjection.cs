using Client.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Client.Hybrid;

public static class DependencyInjection
{
    /// <summary>
    /// Lets the clients of <c>AddFlowRateClient</c> join hybrid sessions, the ones the client calls "Voice and
    /// video": talk, show a screen, watch the screens of others. libwebrtc and the media engine are loaded at the
    /// first join, not here.
    /// </summary>
    /// <remarks>
    /// Without a media engine the host talks and listens in PCM, sends pictures it encodes itself
    /// (<c>EncodedVideoInput</c>) and receives them encoded. <c>AddGStreamerMedia</c> of <c>FlowRate.Client.GStreamer</c>
    /// adds devices, screen and camera capture, decoded pictures, <c>RawVideoInput</c> and the players; a host with an
    /// engine of its own registers its <see cref="IHybridMediaEngine"/>.
    /// </remarks>
    public static IServiceCollection AddFlowRateHybrid(this IServiceCollection services,
        Action<FlowRateHybridOptions>? configure = null)
    {
        var options = new FlowRateHybridOptions();
        configure?.Invoke(options);

        services.TryAddSingleton(provider => new HybridMedia(options, provider.GetService<IHybridMediaEngine>(),
            provider.GetRequiredService<ILoggerFactory>()));
        services.TryAddSingleton(provider => new HybridSessions(provider.GetRequiredService<HybridMedia>(), options,
            provider.GetRequiredService<ILoggerFactory>()));
        return services;
    }
}
