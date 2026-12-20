using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reactive.Disposables;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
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

public sealed partial class AppearanceControl : ViewControl<AppearanceControlVM>
{
    public AppearanceControl()
    {
        InitializeComponent();
        ColorGroups.ItemsSource = _shownGroups;

        this.WhenActivated(disposables =>
        {
            var viewModel = ViewModel!;

            ShowColorGroups(viewModel.Editor);
            viewModel.PropertyChanged += OnViewModelChanged;
            Disposable.Create(() =>
            {
                viewModel.PropertyChanged -= OnViewModelChanged;
                _groupsVersion++;
            }).DisposeWith(disposables);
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

    // The color groups of the editor that are built so far; the rest follow one at a time
    private readonly ObservableCollection<ThemeTokenGroupVM> _shownGroups = new();

    // Bumped when the groups being added are no longer wanted
    private int _groupsVersion;

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppearanceControlVM.Editor))
            ShowColorGroups(ViewModel?.Editor);
    }

    // A group is a card of up to a dozen color rows, each with its picker: built all at once they hold the page up
    // for a moment when it opens with a theme of the user. Each group gets a turn of its own, after the page is drawn
    private void ShowColorGroups(ThemeEditorVM? editor)
    {
        IReadOnlyList<ThemeTokenGroupVM> groups = editor?.Groups ?? [];

        // Groups built before the page was left are kept, and the adding goes on after them
        var isStarted = _shownGroups.Count <= groups.Count && _shownGroups.SequenceEqual(groups.Take(_shownGroups.Count));
        if (isStarted && _shownGroups.Count == groups.Count)
            return;

        var version = ++_groupsVersion;
        if (!isStarted)
            _shownGroups.Clear();
        PostColorGroup(groups, _shownGroups.Count, version);
    }

    private void PostColorGroup(IReadOnlyList<ThemeTokenGroupVM> groups, int index, int version) =>
        Dispatcher.UIThread.Post(() => AddColorGroup(groups, index, version), DispatcherPriority.Background);

    private void AddColorGroup(IReadOnlyList<ThemeTokenGroupVM> groups, int index, int version)
    {
        if (version != _groupsVersion || index >= groups.Count)
            return;

        _shownGroups.Add(groups[index]);
        PostColorGroup(groups, index + 1, version);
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
