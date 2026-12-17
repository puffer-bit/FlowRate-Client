using Avalonia;
using Avalonia.Controls;
using Client.ViewModels.Sessions.Hybrid;

namespace Client.Views.Sessions.Hybrid;

/// <summary>
/// The menu of a right click on the microphone and the sound buttons of a voice session: the device to
/// use and the way to the audio settings, read anew each time it opens.
/// </summary>
public static class AudioSettingsMenu
{
    public static readonly AttachedProperty<AudioDeviceMenuVM?> MenuProperty =
        AvaloniaProperty.RegisterAttached<Button, AudioDeviceMenuVM?>("Menu", typeof(AudioSettingsMenu));

    static AudioSettingsMenu() =>
        MenuProperty.Changed.AddClassHandler<Button>((button, e) => Attach(button, e.NewValue as AudioDeviceMenuVM));

    public static AudioDeviceMenuVM? GetMenu(Button button) => button.GetValue(MenuProperty);
    public static void SetMenu(Button button, AudioDeviceMenuVM? value) => button.SetValue(MenuProperty, value);

    private static void Attach(Button button, AudioDeviceMenuVM? menu)
    {
        if (menu == null)
        {
            button.ContextFlyout = null;
            return;
        }

        var flyout = new Flyout
        {
            Placement = PlacementMode.TopEdgeAlignedLeft,
            Content = new AudioDeviceMenu { DataContext = menu, Owner = button }
        };
        flyout.Opening += (_, _) => _ = menu.RefreshAsync();
        button.ContextFlyout = flyout;
    }
}
