using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Client.Application.Links;
using Client.Avalonia.Controls.Menus;
using Client.Avalonia.Localization;
using Client.Views.Main;

namespace Client.Views.Sessions.Hybrid;

/// <summary>
/// The menu of a right click on the microphone and the sound buttons of a voice session: it leads to the
/// audio settings by their link.
/// </summary>
public static class AudioSettingsMenu
{
    /// <summary>The section of the audio settings the button is about; it names the item of the menu.</summary>
    public static readonly AttachedProperty<string?> SectionProperty =
        AvaloniaProperty.RegisterAttached<Button, string?>("Section", typeof(AudioSettingsMenu));

    static AudioSettingsMenu() =>
        SectionProperty.Changed.AddClassHandler<Button>((button, e) => Attach(button, e.NewValue as string));

    public static string? GetSection(Button button) => button.GetValue(SectionProperty);
    public static void SetSection(Button button, string? value) => button.SetValue(SectionProperty, value);

    private static void Attach(Button button, string? section)
    {
        if (section == null)
        {
            button.ContextFlyout = null;
            return;
        }

        var item = new MenuItemButton();
        item.Bind(ContentControl.ContentProperty, Strings.Observe(section == "audio.microphone"
            ? "main.voice.microphoneSettings"
            : "main.voice.outputSettings"));
        if (global::Avalonia.Application.Current?.TryFindResource("GearIcon", out var icon) == true)
            item.Icon = icon as IImage;
        FlyoutMenu.SetCloseOnClick(item, true);
        item.Click += (_, _) =>
        {
            if (FlowRateLinks.Parse(FlowRateLinks.Settings("audio", section)) is { } link)
                _ = button.FindAncestorOfType<MainView>()?.ViewModel?.OpenLinkAsync(link);
        };

        button.ContextFlyout = new Flyout { Content = item };
    }
}
