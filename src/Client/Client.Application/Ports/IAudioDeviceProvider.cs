using Client.Core.Media;


namespace Client.Application.Ports;

public interface IAudioDeviceProvider
{
    /// <summary>
    /// Raised when a capture device is plugged in, removed or reconfigured. May be raised from a
    /// non-UI thread.
    /// </summary>
    event Action? InputDevicesChanged;

    IReadOnlyList<AudioDeviceInfo> GetInputDevices();
    IReadOnlyList<AudioDeviceInfo> GetOutputDevices();
    event Action? OutputDevicesChanged;
    void SetOutputDevice(string? id, string? name);
    void SetOutputVolume(double volume);

    /// <summary>What the audio of this platform can do.</summary>
    AudioCapabilities Capabilities => AudioCapabilities.Full;

    /// <summary>
    /// Whether the devices are hidden until the user lets the app use the microphone, as in a browser.
    /// <see cref="InputDevicesChanged"/> is raised when that changes.
    /// </summary>
    bool IsAccessNeeded => false;

    /// <summary>
    /// Asks the user to let the app use the microphone, for the names of the devices.
    /// </summary>
    /// <returns>Null when given, otherwise the words of the platform about why not.</returns>
    Task<string?> RequestAccessAsync() => Task.FromResult<string?>(null);
}
