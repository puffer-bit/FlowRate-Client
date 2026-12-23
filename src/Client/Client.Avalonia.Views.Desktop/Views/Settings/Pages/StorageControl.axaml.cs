using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Client.ViewModels.Settings.Pages;
using Client.Views.Common;
using Client.Views.Dialogs;
using Client.Views.Shared;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace Client.Views.Settings.Pages;

public sealed partial class StorageControl : ViewControl<StorageControlVM>
{
    public StorageControl()
    {
        InitializeComponent();

        this.WhenActivated(disposables =>
        {
            ViewModel!.ShowMessageBox.RegisterMessageBoxHandler(this).DisposeWith(disposables);
        });
    }

    private void OnOpenFolder(object? sender, RoutedEventArgs e) => UiTask.Run(OpenFolderAsync);

    private async Task OpenFolderAsync()
    {
        if (ViewModel?.LogDirectory is not { } path || TopLevel.GetTopLevel(this) is not { } topLevel)
            return;

        try
        {
            await topLevel.Launcher.LaunchDirectoryInfoAsync(Directory.CreateDirectory(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Nothing to open: the folder cannot be created here
        }
    }
}
