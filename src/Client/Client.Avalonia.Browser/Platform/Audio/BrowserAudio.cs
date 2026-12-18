using System;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;

namespace Client.Browser.Platform.Audio;

/// <summary>
/// The imports of wwwroot/media/audio.js: the audio context of the page, its devices, its output, the
/// microphone test and the interface sounds. peer.js takes the voices and the microphone from it too.
/// </summary>
internal static partial class BrowserAudio
{
    public const string ModuleName = "flowrate-audio";

    /// <summary>Where the module is, from the folder of dotnet.js.</summary>
    public const string ModuleUrl = "../media/audio.js";

    /// <summary>The devices as audio.js last reported them, read by <see cref="BrowserAudioDeviceProvider"/>.</summary>
    public static string? Devices { get; private set; }

    /// <summary>Raised with <see cref="Devices"/> when they change, on the thread of the page.</summary>
    public static event Action<string>? DevicesChanged;

    /// <summary>
    /// Loads the module and the worklet of the microphone, and starts watching the devices: before the first
    /// session, test or sound.
    /// </summary>
    public static async Task LoadAsync()
    {
        await JSHost.ImportAsync(ModuleName, ModuleUrl);
        await InitAsync(OnDevices);
    }

    private static void OnDevices(string json)
    {
        Devices = json;
        DevicesChanged?.Invoke(json);
    }

    [JSImport("init", ModuleName)]
    private static partial Task InitAsync([JSMarshalAs<JSType.Function<JSType.String>>] Action<string> onDevices);

    [JSImport("requestAccess", ModuleName)]
    public static partial Task<string> RequestAccessAsync();

    /// <summary>Whether rnnoise.wasm loaded: the neural noise suppression and the voice detection work then.</summary>
    [JSImport("hasRnnoise", ModuleName)]
    public static partial bool HasRnnoise();

    [JSImport("canChooseOutput", ModuleName)]
    public static partial bool CanChooseOutput();

    [JSImport("setOutputDevice", ModuleName)]
    public static partial void SetOutputDevice(string? deviceId);

    [JSImport("setOutputVolume", ModuleName)]
    public static partial void SetOutputVolume(double volume);

    [JSImport("createTest", ModuleName)]
    public static partial JSObject CreateTest(
        [JSMarshalAs<JSType.Function<JSType.Number, JSType.String>>] Action<int, string> callback);

    [JSImport("startTest", ModuleName)]
    public static partial void StartTest(JSObject test, string? deviceId, double volume, bool isLoopbackEnabled,
        int noiseSuppression, bool echoCancellation, bool autoGainControl, double thresholdDb,
        bool isVoiceDetectionEnabled, bool isAdaptiveThresholdEnabled);

    [JSImport("stopTest", ModuleName)]
    public static partial void StopTest(JSObject test);

    [JSImport("setTestVolume", ModuleName)]
    public static partial void SetTestVolume(JSObject test, double volume);

    [JSImport("setTestLoopback", ModuleName)]
    public static partial void SetTestLoopback(JSObject test, bool isEnabled);

    [JSImport("setTestGate", ModuleName)]
    public static partial void SetTestGate(JSObject test, double thresholdDb, bool isVoiceDetectionEnabled,
        bool isAdaptiveThresholdEnabled);

    [JSImport("loadSound", ModuleName)]
    public static partial void LoadSound(int id, [JSMarshalAs<JSType.MemoryView>] Span<byte> pcm, int channels,
        int sampleRate);

    [JSImport("playSound", ModuleName)]
    public static partial void PlaySound(int id, double volume);

    [JSImport("stopSound", ModuleName)]
    public static partial void StopSound(int id);

    [JSImport("releaseSound", ModuleName)]
    public static partial void ReleaseSound(int id);
}
