using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using Client.Application.Ports;
using Client.Core.Media;
using Client.Core.Settings;
using Microsoft.Extensions.Logging;

namespace Client.Browser.Platform.Audio;

/// <summary>
/// The microphones and outputs the browser lists, kept as audio.js last reported them: the browser lists
/// them only asynchronously, and names them only once the page may use the microphone.
/// </summary>
internal sealed partial class BrowserAudioDeviceProvider : IAudioDeviceProvider
{
    // The browser has one suppressor of its own, on or off, which the levels between all turn on; RNNoise of
    // rnnoise.wasm gives the neural levels and the voice detection, as on the desktop, where it loaded
    private static NoiseSuppressionLevel[] NoiseSuppressionLevels(bool hasRnnoise) => hasRnnoise
        ? [NoiseSuppressionLevel.Off, NoiseSuppressionLevel.Moderate, NoiseSuppressionLevel.Neural,
            NoiseSuppressionLevel.NeuralAndWebRtc]
        : [NoiseSuppressionLevel.Off, NoiseSuppressionLevel.Moderate];

    private IReadOnlyList<AudioDeviceInfo> _inputs = [];
    private IReadOnlyList<AudioDeviceInfo> _outputs = [];
    private bool _hasAccess;
    private readonly ILogger _logger;

    public BrowserAudioDeviceProvider(ILogger<BrowserAudioDeviceProvider> logger)
    {
        _logger = logger;

        // A singleton of the page, made after the first report
        BrowserAudio.DevicesChanged += OnDevices;
        if (BrowserAudio.Devices is { } devices)
            Read(devices);
    }

    public event Action? InputDevicesChanged;
    public event Action? OutputDevicesChanged;

    public AudioCapabilities Capabilities { get; } =
        new(NoiseSuppressionLevels(BrowserAudio.HasRnnoise()), HasVoiceDetection: BrowserAudio.HasRnnoise(),
            CanChooseOutputDevice: BrowserAudio.CanChooseOutput());

    public bool IsAccessNeeded => !_hasAccess;

    public IReadOnlyList<AudioDeviceInfo> GetInputDevices() => _inputs;

    public IReadOnlyList<AudioDeviceInfo> GetOutputDevices() => _outputs;

    public void SetOutputDevice(string? id, string? name) => BrowserAudio.SetOutputDevice(id);

    public void SetOutputVolume(double volume) => BrowserAudio.SetOutputVolume(volume);

    public async Task<string?> RequestAccessAsync()
    {
        var error = await BrowserAudio.RequestAccessAsync();
        if (error.Length == 0)
            return null;

        LogAccessRefused(_logger, error);
        return error;
    }

    private void OnDevices(string json)
    {
        if (!Read(json))
            return;

        InputDevicesChanged?.Invoke();
        OutputDevicesChanged?.Invoke();
    }

    /// <summary>What audio.js reports: <c>{ inputs, outputs, hasAccess }</c>, each device <c>{ id, name, isDefault }</c>.</summary>
    private bool Read(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            _inputs = ReadDevices(root.GetProperty("inputs"));
            _outputs = ReadDevices(root.GetProperty("outputs"));
            _hasAccess = root.GetProperty("hasAccess").GetBoolean();
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            LogDevicesUnreadable(_logger, exception);
            return false;
        }

        return true;
    }

    private static AudioDeviceInfo[] ReadDevices(JsonElement devices)
    {
        var result = new List<AudioDeviceInfo>();

        foreach (var device in devices.EnumerateArray())
        {
            result.Add(new AudioDeviceInfo(device.GetProperty("id").GetString()!, device.GetProperty("name").GetString()!,
                device.GetProperty("isDefault").GetBoolean()));
        }

        return result.ToArray();
    }

    [LoggerMessage(LogLevel.Warning, "The browser did not let the page use the microphone: {Error}")]
    private static partial void LogAccessRefused(ILogger logger, string error);

    [LoggerMessage(LogLevel.Error, "The devices the browser reported could not be read")]
    private static partial void LogDevicesUnreadable(ILogger logger, Exception exception);
}
