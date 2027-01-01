using Avalonia.Controls;
using Avalonia;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Client.ViewModels.Settings.Pages;
using Client.Views.Common;

namespace Client.Views.Settings.Pages;

public sealed partial class AboutControl : ViewControl<AboutControlVM>
{
    public AboutControl()
    {
        InitializeComponent();
    }

    // The release notes come from the network: asked for once the page is seen, not when the settings
    // build it ahead of time
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        LoadReleaseNotesIfShown();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty)
            LoadReleaseNotesIfShown();
    }

    // Looked at once the dispatcher is done with what it is doing: a page that is built ahead of time is
    // shown for a moment to be laid out and hidden again, and is not seen
    private void LoadReleaseNotesIfShown()
    {
        if (!IsVisible)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible && TopLevel.GetTopLevel(this) != null && ViewModel is { } viewModel)
                _ = viewModel.ReleaseHistory.EnsureLoadedAsync();
        }, DispatcherPriority.Loaded);
    }

    private void OnReleaseClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: System.Uri url })
            _ = TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(url);
    }

    // The terms and the policy, each with its address in the button
    private void OnDocumentClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: System.Uri url })
            _ = TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(url);
    }

    // Opened by the system, in the browser of the user
    private void OnRepositoryClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel)
            _ = TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(viewModel.RepositoryUrl);
    }
}
