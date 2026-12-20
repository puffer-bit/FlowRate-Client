using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Client.Application.Ports;
using Client.Application.Ports.Repositories;
using Client.Application.Settings;
using Client.Core.Settings;
using Client.Tools.AppInfo;
using Client.Tools.HardwareIdentifier;
using Client.Tools.Logging;
using Serilog.Events;

namespace Client.Services.Logging;

/// <summary>
/// The journal of the client, kept by <see cref="ClientLogging"/>, and the logs of its native libraries.
/// </summary>
public sealed class DebugAndLogService : IDebugAndLogService
{
    private readonly IDebugSettingsRepository _settings;
    private readonly IReadOnlyList<INativeLog> _nativeLogs;

    public DebugAndLogService(IDebugSettingsRepository settings, IEnumerable<INativeLog> nativeLogs)
    {
        _settings = settings;
        _nativeLogs = nativeLogs.ToList();
        NativeLogSources = _nativeLogs.Select(log => log.Source).Distinct().ToList();
    }

    public IReadOnlyCollection<NativeLogSource> NativeLogSources { get; }

    public string? LogDirectory => ClientLogging.LogDirectory;

    public Task<long> GetLogFilesSizeAsync() =>
        LogDirectory is { } directory ? Task.Run(() => LogFiles.Size(directory)) : Task.FromResult(0L);

    public Task ClearLogFilesAsync() =>
        LogDirectory is { } directory ? Task.Run(() => LogFiles.Clear(directory)) : Task.CompletedTask;

    public Task WriteArchiveAsync(Stream destination) => Task.Run(async () =>
    {
        var settings = DebugSettings.Current;
        var system = new StringBuilder(ClientLogging.DescribeEnvironment());

        foreach (var gpu in GpuInfo.GetGpuInfo())
            system.Append("GPU: ").Append(gpu.Vendor).Append(' ').AppendLine(gpu.Name);

        system.Append("Native logs: ")
            .AppendLine(string.Join(", ", NativeLogSources.Select(source => $"{source} {settings.LogLevelOf(source)}")));
        system.Append("Video: ").AppendLine(VideoSettings.Current.ToString());

        await LogFiles.WriteArchiveAsync(destination, LogDirectory, system.ToString(), ClientLogging.Memory.Snapshot());
    });

    public async Task ApplyAsync() => Apply(await _settings.GetAsync());

    public Task<DebugSettings> GetSettingsAsync() => _settings.GetAsync();

    public async Task SaveSettingsAsync(DebugSettings settings)
    {
        await _settings.SaveAsync(settings);
        Apply(settings);
    }

    private void Apply(DebugSettings settings)
    {
        settings = settings.Normalize();

        ClientLogging.LevelSwitch.MinimumLevel = LaunchOptions.Current.LogLevel ?? (settings.JournalLevel is { } level
            ? ToSerilog(level)
            : ClientLogging.DefaultLevel);
        ClientLogging.IsWritingToFiles = !LaunchOptions.Current.NoFileLogging && settings.WriteToFiles;

        foreach (var log in _nativeLogs)
            log.SetLevel(settings.LogLevelOf(log.Source));

        DebugSettings.Apply(settings);
    }

    private static LogEventLevel ToSerilog(JournalLevel level) => level switch
    {
        JournalLevel.Verbose => LogEventLevel.Verbose,
        JournalLevel.Debug => LogEventLevel.Debug,
        JournalLevel.Warning => LogEventLevel.Warning,
        JournalLevel.Error => LogEventLevel.Error,
        _ => LogEventLevel.Information
    };
}
