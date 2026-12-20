using System;
using System.Collections.Generic;
using System.IO;
using System.Reactive.Disposables;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Client.Avalonia.Localization;
using Client.Avalonia.Styles.Animation;
using Client.Services;
using Client.ViewModels.Sessions.Chat;
using Client.Views.Common;
using Client.Views.Dialogs;
using Client.Views.Shared;
using Client.Views.Shared.Chat;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace Client.Views.Sessions.Chat;

public sealed partial class ChatSessionControl : ViewControl<ActiveChatSessionVM>
{
    private readonly ChatScrollController _scroll;
    private IDisposable? _dropOverlayHide;

    internal ChatSelectionController Selection { get; }

    public ChatSessionControl()
    {
        InitializeComponent();
        _scroll = new ChatScrollController(MessagesList, () => ViewModel);
        Selection = new ChatSelectionController(MessagesList);

        // Files dropped anywhere on the chat are attached to the message being typed
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragEnterEvent, OnDragOver);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);

        this.WhenActivated(disposables =>
        {
            // The template reuses this view for every chat, and cached chats outlive it,
            // so the subscriptions to one chat end as soon as another one is shown
            this.WhenViewModelChanged((vm, subscriptions) =>
            {
                Selection.Clear();
                vm.ShowMessageBox.RegisterMessageBoxHandler(this).DisposeWith(subscriptions);
                vm.StatusBar.ShowInfo.RegisterDialogHandler(this, () => new ChatInfoView())
                    .DisposeWith(subscriptions);

                vm.Composer.PickAttachmentFiles.RegisterHandler(async interaction =>
                    interaction.SetOutput(await PickFiles())).DisposeWith(subscriptions);

                void FocusMention() => Dispatcher.UIThread.Post(Composer.FocusInputAtEnd, DispatcherPriority.Background);
                vm.Composer.MentionInserted += FocusMention;
                Disposable.Create(() => vm.Composer.MentionInserted -= FocusMention).DisposeWith(subscriptions);

                vm.PickFileSaveTarget.RegisterHandler(async interaction =>
                    interaction.SetOutput(await PickSaveTarget(interaction.Input))).DisposeWith(subscriptions);

                vm.OpenFileInteraction.RegisterHandler(async interaction =>
                    interaction.SetOutput(await ChatFileLauncher.OpenAsync(this, interaction.Input))).DisposeWith(subscriptions);

                // Each image viewer registers its platform interactions while it is open.
                var viewerSubscription = new SerialDisposable().DisposeWith(subscriptions);
                ObservableExtensions.Subscribe(
                    vm.WatchProperty(nameof(ActiveChatSessionVM.ImageViewer), x => x.ImageViewer),
                    viewer =>
                    {
                        var viewerHandlers = new CompositeDisposable();
                        viewerSubscription.Disposable = viewerHandlers;
                        if (viewer != null)
                        {
                            viewerHandlers.Add(viewer.PickSaveTarget.RegisterHandler(async interaction =>
                                interaction.SetOutput(await PickSaveTarget(interaction.Input))));
                            viewerHandlers.Add(viewer.CopyImageInteraction.RegisterHandler(async interaction =>
                            {
                                var copied = false;
                                try
                                {
                                    using var bitmap = await interaction.Input.LoadOriginalBitmapAsync();
                                    if (bitmap != null)
                                        copied = await ClipboardAccess.SetBitmapAsync(this, bitmap);
                                }
                                catch (Exception)
                                {
                                    // Loading and clipboard failures are reported by the viewer.
                                }
                                interaction.SetOutput(copied);
                            }));
                        }

                        // The keys go to the viewer while it is open, not to the input under it
                        if (viewer != null)
                            Dispatcher.UIThread.Post(() => ImageViewerHost.Focus(), DispatcherPriority.Background);
                        else
                            Dispatcher.UIThread.Post(Composer.FocusInput, DispatcherPriority.Background);
                    }).DisposeWith(subscriptions);

                vm.ScrollToEndInteraction.RegisterHandler(interaction =>
                {
                    _scroll.ScrollToEnd();
                    interaction.SetOutput(RxVoid.Default);
                }).DisposeWith(subscriptions);

                vm.ScrollToMessageIndexInteraction.RegisterHandler(interaction =>
                {
                    _scroll.ScrollIndexToCenter(interaction.Input);
                    interaction.SetOutput(RxVoid.Default);
                }).DisposeWith(subscriptions);

                // The next message can be typed right away, also after sending with the button or an edit
                ObservableExtensions.Subscribe(vm.Composer.WatchProperty(nameof(ChatComposerVM.IsMessageSending), x => x.IsMessageSending)
                        .Skip(1)
                        .Where(sending => !sending),
                    _ => Dispatcher.UIThread.Post(Composer.FocusInput, DispatcherPriority.Background))
                    .DisposeWith(subscriptions);
                void OnInputFocusRequested() => Dispatcher.UIThread.Post(Composer.FocusInput, DispatcherPriority.Background);
                vm.Composer.InputFocusRequested += OnInputFocusRequested;
                Disposable.Create(() => vm.Composer.InputFocusRequested -= OnInputFocusRequested).DisposeWith(subscriptions);

                // Choosing Reply moves the caret to the input so the answer can be typed right away
                ObservableExtensions.Subscribe(vm.Composer.WatchProperty(nameof(ChatComposerVM.ReplyPreview), x => x.ReplyPreview)
                        .Where(reply => reply != null),
                    _ => Dispatcher.UIThread.Post(Composer.FocusInput, DispatcherPriority.Background))
                    .DisposeWith(subscriptions);

                // Choosing Edit puts the text into the input; the caret goes after it
                ObservableExtensions.Subscribe(vm.Composer.WatchProperty(nameof(ChatComposerVM.EditMessage), x => x.EditMessage)
                        .Where(edited => edited != null),
                    _ => Dispatcher.UIThread.Post(Composer.FocusInputAtEnd, DispatcherPriority.Background))
                    .DisposeWith(subscriptions);

                // A chat opens at its newest message, also one that was shown before and scrolled away from
                _scroll.ScrollToEnd();
                _scroll.Follow(vm).DisposeWith(subscriptions);
            }).DisposeWith(disposables);
        });
    }

    /// <summary>
    /// Shows the newest message; for the chat that was shown last and is opened again.
    /// </summary>
    public void ScrollToNewest() => _scroll.ScrollToEnd();

    private async Task<IReadOnlyList<PickedFile>> PickFiles()
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage == null)
            return [];

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Strings.Get("chat.attach.tooltip"),
            AllowMultiple = true,
            FileTypeFilter =
            [
                PickedFiles.AnyFileType(Strings.Get("chat.attach.filter.all")),
                PickedFiles.ImageFileType(Strings.Get("chat.attach.filter.images"))
            ]
        });

        // The files stay open: they are read when the message is sent
        var picked = await PickedFiles.FromAsync(files);

        Composer.FocusInput();
        return picked;
    }

    private async Task<Stream?> PickSaveTarget(string fileName)
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage == null)
            return null;

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = fileName,
            ShowOverwritePrompt = true
        });

        return file == null ? null : await file.OpenWriteAsync();
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var hasFiles = e.DataTransfer.Contains(DataFormat.File);
        e.DragEffects = hasFiles ? DragDropEffects.Copy : DragDropEffects.None;
        ShowDropOverlay(hasFiles);
        e.Handled = true;
    }

    // Also raised on the way from one part of the chat to another, where entering the next one follows
    // before anything is drawn
    private void OnDragLeave(object? sender, DragEventArgs e) => ShowDropOverlay(false);

    // Fades in and out, as long as the animation settings say
    private void ShowDropOverlay(bool isShown)
    {
        _dropOverlayHide?.Dispose();
        _dropOverlayHide = null;

        if (isShown)
        {
            Presence.SetIsLeaving(DropOverlay, false);
            DropOverlay.IsVisible = true;
        }
        else if (DropOverlay.IsVisible)
        {
            Presence.SetIsLeaving(DropOverlay, true);
            _dropOverlayHide = DispatcherTimer.RunOnce(() =>
            {
                DropOverlay.IsVisible = false;
                Presence.SetIsLeaving(DropOverlay, false);
            }, Presence.LeaveTime);
        }
    }

    private void OnDrop(object? sender, DragEventArgs e) => UiTask.Run(() => DropAsync(e));

    private async Task DropAsync(DragEventArgs e)
    {
        ShowDropOverlay(false);
        if (ViewModel is not { } vm || e.DataTransfer.TryGetFiles() is not { } files)
            return;

        e.Handled = true;
        vm.Composer.AddAttachments(await PickedFiles.FromAsync(files));
        Composer.FocusInput();
    }

    // Tunnels, so Esc closes the image before the input under it takes the key for itself
    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && ViewModel is { IsImageViewerOpen: true } vm)
        {
            vm.CloseImageViewer();
            e.Handled = true;
        }
    }
}
