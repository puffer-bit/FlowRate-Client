using Client.Core.Media;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>One device of <see cref="AudioDeviceMenuVM"/>; a null device is the system default one.</summary>
public sealed class AudioDeviceChoiceVM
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
