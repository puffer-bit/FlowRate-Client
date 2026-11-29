using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Client.Application.Settings;
using Client.Avalonia.Localization;
using Client.ViewModels.Dialogs;
using Client.ViewModels.Settings.Pages;
using Client.Views.Common;
using Client.Views.Dialogs;
using ReactiveUI.Primitives;
using ReactiveUI;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.Views.Settings.Pages;

public partial class AppearanceControl : ViewControl<AppearanceControlVM>
{
    public AppearanceControl()
    {
        InitializeComponent();

        this.WhenActivated(disposables =>
        {
            var viewModel = ViewModel!;
            viewModel.CopyText.RegisterHandler(async interaction =>
            {
                await ClipboardAccess.SetTextAsync(this, interaction.Input);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);
            viewModel.PasteText.RegisterHandler(async interaction =>
                interaction.SetOutput(TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard
                    ? await clipboard.TryGetTextAsync()
                    : null)).DisposeWith(disposables);
            viewModel.PickThemeSaveTarget.RegisterHandler(async interaction =>
                interaction.SetOutput(await PickSaveTargetAsync(interaction.Input))).DisposeWith(disposables);
            viewModel.PickThemeFile.RegisterHandler(async interaction =>
                interaction.SetOutput(await PickFileAsync())).DisposeWith(disposables);
            viewModel.ConfirmDeleteTheme.RegisterHandler(async interaction =>
                interaction.SetOutput(await ConfirmDeleteAsync(interaction.Input))).DisposeWith(disposables);
        });
    }

    private static FilePickerFileType ThemeFiles => new(Strings.Get("settings.appearance.themeFile"))
    {
        Patterns = ["*" + ThemeSharing.FileExtension]
    };

    private async Task<Stream?> PickSaveTargetAsync(string fileName)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return null;

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = fileName,
            DefaultExtension = ThemeSharing.FileExtension.TrimStart('.'),
            FileTypeChoices = [ThemeFiles],
            ShowOverwritePrompt = true
        });

        return file == null ? null : await file.OpenWriteAsync();
    }

    private async Task<Stream?> PickFileAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return null;

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = [ThemeFiles, FilePickerFileTypes.All]
        });

        return files.FirstOrDefault() is { } file ? await file.OpenReadAsync() : null;
    }

    private async Task<bool> ConfirmDeleteAsync(string name)
    {
        var box = new MessageBoxVM(Icon.Question, Buttons.YesNo,
            Strings.Format("settings.appearance.deleteTheme.confirm", ("name", name)),
            Strings.Get("settings.appearance.deleteTheme.title"));
        return await MessageBoxInteraction.ShowAsync(box, this) == Client.ViewModels.Dialogs.Result.Yes;
    }
}
