using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Client.Hybrid;

public static class DependencyInjection
{
    /// <summary>
    /// Lets the clients of <c>AddFlowRateClient</c> join hybrid sessions, the ones the client calls "Voice and
    /// video": talk, show a screen, watch the screens of others. GStreamer and libwebrtc are loaded at the first
    /// join, not here.
    /// </summary>
    public static IServiceCollection AddFlowRateHybrid(this IServiceCollection services,
        Action<FlowRateHybridOptions>? configure = null)
    {
        var options = new FlowRateHybridOptions();
        configure?.Invoke(options);

        services.TryAddSingleton(provider => new HybridMedia(options, provider.GetRequiredService<ILoggerFactory>()));
        services.TryAddSingleton(provider => new HybridSessions(provider.GetRequiredService<HybridMedia>(), options,
            provider.GetRequiredService<ILoggerFactory>()));
        return services;
    }
}
