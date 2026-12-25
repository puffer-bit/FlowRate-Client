using Client.Hosting;
using Client.Hybrid;
using Client.GStreamer.Loader;
using Client.GStreamer.Audio;
using Client.GStreamer.Hybrid;
using Client.TestBot;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Events;
using Client.Application.Ports;
using Client.TestBot.Accounts;

BotOptions? options;

try
{
    options = BotOptions.Parse(args);
}
catch (ArgumentException exception)
{
    Console.Error.WriteLine(exception.Message);
    Console.Error.WriteLine();
    Console.Error.WriteLine(BotOptions.Usage);
    return 2;
}

if (options == null)
{
    Console.WriteLine(BotOptions.Usage);
    return 0;
}

// The bot runs on the GStreamer installed on the system, not on the bundle of the client, unless
// FLOWRATE_BOT_BUNDLED_GST=1 asks for the bundle: an older system one may differ, as the VA-API
// encoders of 1.24 that ignore most keyframe requests
var installedGst = Environment.GetEnvironmentVariable("FLOWRATE_BOT_BUNDLED_GST") != "1";
GstNativeLibraryResolver.Register(useInstalledRuntime: installedGst);

// Branches are built for these kinds whenever the decoder can deliver them
if (options.GpuFrames)
    Client.Core.Media.VideoSurfaceSupport.Set(Client.Core.Media.VideoSurfaceKinds.DmaBuf |
        Client.Core.Media.VideoSurfaceKinds.CudaGl | Client.Core.Media.VideoSurfaceKinds.D3D11Shared |
        Client.Core.Media.VideoSurfaceKinds.YuvMemory);

if (options.GpuFramesFailAfter is { } failAfter)
    _ = Task.Delay(failAfter).ContinueWith(_ =>
        Client.Core.Media.VideoSurfaceSupport.ReportFailure(Client.Core.Media.VideoSurfaceKinds.DmaBuf |
            Client.Core.Media.VideoSurfaceKinds.CudaGl | Client.Core.Media.VideoSurfaceKinds.D3D11Shared |
            Client.Core.Media.VideoSurfaceKinds.YuvMemory));

Log.Logger = BotLogging.Create(options.Verbose ? LogEventLevel.Verbose : LogEventLevel.Information);

var dataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "FlowRate", "TestBot");

// The same transient registrations the desktop client uses, so every bot gets its own connection. The accounts, the
// keys of the devices and the trusted certificates go into the state folder of the bot, as for any bot
var services = new ServiceCollection()
    .AddFlowRateClient(client => client.StateDirectory = dataDirectory)
    .AddFlowRateHybrid(hybrid => hybrid.PlaysAudio = options.Listen)
    .AddGStreamerMedia(gstreamer => gstreamer.UsesInstalledRuntime = true)
    .AddSingleton(provider => new BotAccountStore(provider.GetRequiredService<ISecretVault>(), dataDirectory))
    .AddBotLogging(Log.Logger)
    .BuildServiceProvider();

var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Client.TestBot");

await using var owner = options.BotAccounts || options.DeleteBots
    ? new BotOwner(options, services, services.GetRequiredService<BotAccountStore>(),
        services.GetRequiredService<ILogger<BotOwner>>())
    : null;

if (options.DeleteBots)
{
    try
    {
        ProgramLog.BotsDeleted(logger, await owner!.DeleteBotsAsync(CancellationToken.None));
        return 0;
    }
    catch (InvalidOperationException exception)
    {
        ProgramLog.BotFailed(logger, exception.Message);
        return 1;
    }
    finally
    {
        await Log.CloseAndFlushAsync();
    }
}

if (!GStreamerRuntime.Load(services.GetRequiredService<ILogger<GstLoader>>(), useInstalledRuntime: installedGst))
{
    ProgramLog.GStreamerInitFailed(logger);
    return 1;
}

AudioInput input;

try
{
    input = options.File == null
        ? new ToneAudioInput(options.ToneFrequency)
        : new FileAudioInput(await FileAudioSource.PrepareAsync(options.File, options.RawSampleRate, options.RawChannels));
}
catch (Exception exception) when (exception is IOException or InvalidOperationException)
{
    ProgramLog.InputFailed(logger, exception.Message);
    return 1;
}

// The statistics of the media are read only while something shows or writes them
if (options.PerfJournal != Client.Core.Settings.MediaPerfJournalMode.Off)
    Client.Core.Settings.DebugSettings.Apply(Client.Core.Settings.DebugSettings.Current with
    {
        MediaPerfJournal = options.PerfJournal,
        MediaPerfSummarySeconds = 5
    });

// The media of the SDK: libwebrtc over the GStreamer loaded above, the voices played aloud only with --listen
var hybrid = services.GetRequiredService<HybridSessions>();

try
{
    hybrid.LoadMedia();
}
catch (InvalidOperationException)
{
    ProgramLog.LibWebRTCMissing(logger);
    return 1;
}

using var stop = new CancellationTokenSource();

Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    stop.Cancel();
};

var stats = new LoadStats(services.GetRequiredService<ILogger<LoadStats>>());
var bots = Enumerable.Range(0, options.Count)
    .Select(index => new VoiceBot(index, options, ToneOf(index) ?? input, services, hybrid, stats, owner))
    .ToList();

// Equal tones drift in phase against each other and their sum swells and fades, so each bot gets
// its own pitch: a step that is not a simple ratio keeps them from beating together. The pitches
// wrap around within a few octaves, so a crowd of bots stays well below the Nyquist frequency
const double ToneStep = 37;
const double ToneRange = 4000;

AudioInput? ToneOf(int index) =>
    options.File == null && index > 0 ? new ToneAudioInput(options.ToneFrequency + index * ToneStep % ToneRange) : null;

ProgramLog.Starting(logger, bots.Count, options.Host, options.Port);

var exitCode = 0;
using var reportStop = new CancellationTokenSource();
var report = stats.ReportForeverAsync(options.StatsInterval, reportStop.Token);

try
{
    await Task.WhenAll(bots.Select((bot, index) => RunBotAsync(bot, index * options.Ramp, stop.Token)));
}
finally
{
    await Task.WhenAll(bots.Select(bot => bot.StopAsync()));
    await reportStop.CancelAsync();
    await report;
    await Log.CloseAndFlushAsync();
}

return exitCode;

async Task RunBotAsync(VoiceBot bot, TimeSpan delay, CancellationToken cancellationToken)
{
    try
    {
        await Task.Delay(delay, cancellationToken);
        await bot.RunAsync(cancellationToken);
    }
    catch (OperationCanceledException)
    {
        // Cancelled on purpose: nothing is left to do
    }
    catch (Exception exception)
    {
        // One failing bot must not take the others down
        ProgramLog.BotFailed(logger, exception.Message);
        stats.BotFailed();
        exitCode = 1;
    }
}
