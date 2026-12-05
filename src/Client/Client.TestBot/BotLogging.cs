using Client.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Events;

namespace Client.TestBot;

/// <summary>
/// The journal of the bot: the console only, built from the packaged libraries alone, as any bot would.
/// </summary>
internal static class BotLogging
{
    private const string Template = "[{Timestamp:HH:mm:ss.fff} {Level:u3}] [{SourceContext}] {Message:l}{NewLine}{Exception}";

    public static Serilog.Core.Logger Create(LogEventLevel level) => new LoggerConfiguration()
        .MinimumLevel.Is(level)
        .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
        .MinimumLevel.Override("System", LogEventLevel.Warning)
        // The native libraries choose themselves how much they say
        .MinimumLevel.Override(NativeLogCategories.Prefix, LogEventLevel.Verbose)
        .Enrich.FromLogContext()
        .WriteTo.Console(outputTemplate: Template)
        .CreateLogger();

    /// <remarks>The caller owns the logger: flush it with <c>Log.CloseAndFlush</c> on exit.</remarks>
    public static IServiceCollection AddBotLogging(this IServiceCollection services, Serilog.ILogger logger) =>
        services.AddLogging(builder => builder
            .ClearProviders()
            .SetMinimumLevel(LogLevel.Trace)
            .AddSerilog(logger));
}
