using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Client.Application.Settings;
using Client.Avalonia.Localization;
using Client.Core.Media;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// The menu of a right click on the microphone or the sound button of a session: the devices to choose
/// from, the one in use checked, and the way to the audio settings. The list is read when the menu opens.
/// </summary>
public class AudioDeviceMenuVM : ReactiveObject
{
    private readonly IAudioService _audioService;

    /// <summary>Whether the menu is about the output; otherwise about the microphone.</summary>
    public bool IsOutput { get; }

    /// <summary>The section of the audio settings the menu leads to.</summary>
    public string Section => IsOutput ? "audio.output" : "audio.microphone";

    /// <summary>Whether a device can be chosen here; otherwise the system plays through its default one.</summary>
    public bool CanChooseDevice => !IsOutput || _audioService.Capabilities.CanChooseOutputDevice;

    public IReadOnlyList<AudioDeviceChoiceVM> Devices
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = [];

    public AudioDeviceMenuVM(IAudioService audioService, bool isOutput)
    {
        _audioService = audioService;
        IsOutput = isOutput;
    }

    /// <summary>Reads the devices and the saved choice again, as the menu opens.</summary>
    public async Task RefreshAsync()
    {
        try
        {
            await ReadDevicesAsync();
        }
        catch (Exception)
        {
            // The menu keeps the list it had; it is read again the next time it opens
        }
    }

    private async Task ReadDevicesAsync()
    {
        var devices = IsOutput ? _audioService.GetOutputDevices() : _audioService.GetInputDevices();
        var settings = await _audioService.GetSettingsAsync();
        var (savedId, savedName) = IsOutput
            ? (settings.OutputDeviceId, settings.OutputDeviceName)
            : (settings.InputDeviceId, settings.InputDeviceName);

        // The saved device by its identifier, else by its name, as the audio itself finds it
        var saved = savedId == null ? null
            : devices.FirstOrDefault(d => d.Id == savedId) ?? devices.FirstOrDefault(d => d.Name == savedName);

        var defaultDevice = devices.FirstOrDefault(d => d.IsDefault);
        var items = new List<AudioDeviceChoiceVM>
        {
            new(this, null, defaultDevice == null
                    ? Strings.Get("settings.audio.device.systemDefault")
                    : Strings.Format("settings.audio.device.systemDefaultNamed", ("device", defaultDevice.Name)),
                savedId == null, true)
        };
        items.AddRange(devices.Select(d => new AudioDeviceChoiceVM(this, d, d.Name, d == saved, true)));

        // The choice stays shown while its device is unplugged, as in the settings
        if (savedId != null && saved == null)
            items.Add(new AudioDeviceChoiceVM(this, new AudioDeviceInfo(savedId, savedName ?? savedId, false),
                Strings.Format("settings.audio.device.disconnected", ("device", savedName ?? savedId)), true, false));

        Devices = items;
    }

    internal async Task ChooseAsync(AudioDeviceInfo? device)
    {
        try
        {
            await SaveChoiceAsync(device);
        }
        catch (Exception)
        {
            // Not saved, the device in use stays; a failed command would close the application
        }
    }

    private async Task SaveChoiceAsync(AudioDeviceInfo? device)
    {
        // The rest of the settings as saved; running sessions take the new device when it is saved
        var settings = await _audioService.GetSettingsAsync();
        if (IsOutput)
        {
            settings.OutputDeviceId = device?.Id;
            settings.OutputDeviceName = device?.Name;
        }
        else
        {
            settings.InputDeviceId = device?.Id;
            settings.InputDeviceName = device?.Name;
        }
        await _audioService.SaveSettingsAsync(settings);
    }
}

/// <summary>One device of <see cref="AudioDeviceMenuVM"/>; a null device is the system default one.</summary>
public class AudioDeviceChoiceVM
{
    public string Name { get; }
    public bool IsChecked { get; }
    public bool IsAvailable { get; }
    public ReactiveCommand<RxVoid, RxVoid> ChooseCommand { get; }

    public AudioDeviceChoiceVM(AudioDeviceMenuVM menu, AudioDeviceInfo? device, string name, bool isChecked, bool isAvailable)
    {
        Name = name;
        IsChecked = isChecked;
        IsAvailable = isAvailable;
        ChooseCommand = ReactiveCommand.CreateFromTask(() => menu.ChooseAsync(device));
    }
}
