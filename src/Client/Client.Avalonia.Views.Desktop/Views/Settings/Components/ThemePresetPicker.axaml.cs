using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Client.ViewModels.Settings.Pages;

namespace Client.Views.Settings.Components;

/// <summary>
/// The theme presets of the appearance page, picked as cards with a miniature of the main window.
/// A card of the user's own theme has a menu, opened by the right button, to delete it; the right
/// button never picks a theme.
/// </summary>
internal sealed partial class ThemePresetPicker : UserControl
{
    // The card the menu was opened on
    private ThemeCardVM? _menuCard;

    public ThemePresetPicker()
    {
        InitializeComponent();

        // The right button opens the menu of a card and does not pick its theme: the press is stopped
        // before the list selects on it; the release still asks for the menu
        ThemeCards.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(ThemeCards).Properties.IsRightButtonPressed)
                e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    private void OnCardContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control { DataContext: ThemeCardVM { IsCustom: true } card } target ||
            Resources["ThemeCardMenu"] is not Flyout menu)
            return;

        _menuCard = card;
        menu.ShowAt(target, showAtPointer: true);
        e.Handled = true;
    }

    private void OnDeleteThemeClick(object? sender, RoutedEventArgs e)
    {
        if (_menuCard is { } card && DataContext is AppearanceControlVM viewModel)
            viewModel.DeleteThemeCommand.Execute(card).Subscribe();
        _menuCard = null;
    }
}
