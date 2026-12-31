using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Client.Avalonia.Controls.Chat;
using Client.Avalonia.Styles.Animation;
using ReactiveUI;
using ReactiveUI.Primitives;
using Client.Views.Common;
using Client.Views.Dialogs;
using Client.ViewModels.Dialogs;
using Client.Avalonia.Localization;
using Client.ViewModels.Sessions.Chat;
using Client.Views.Shared.Chat;

namespace Client.Views.Sessions.Chat;

public sealed partial class ChatMessageControl : ViewControl<ChatMessageVM>
{
    // The classes of the row's root and what each one follows; the themes of ChatThemes place the parts
    // from them. One handler of the message sets them instead of a binding for each class
    private static readonly (string Class, string Property, Func<ChatMessageVM, bool> Has)[] RootClasses =
    [
        ("pending", nameof(ChatMessageVM.IsOutgoing), vm => vm.IsOutgoing),
        ("mine", nameof(ChatMessageVM.Message), vm => vm.Message.IsMine),
        ("seq-start", nameof(ChatMessageVM.IsSequenceStart), vm => vm.IsSequenceStart),
        ("seq-end", nameof(ChatMessageVM.IsSequenceEnd), vm => vm.IsSequenceEnd),
        ("direct", nameof(ChatMessageVM.IsDirectChat), vm => vm.IsDirectChat),
        ("has-text", nameof(ChatMessageVM.HasPlainText), vm => vm.HasPlainText),
        ("has-link-preview", nameof(ChatMessageVM.HasLinkPreview), vm => vm.HasLinkPreview),
        ("has-app-link", nameof(ChatMessageVM.HasAppLink), vm => vm.HasAppLink),
        ("has-opened-flyout", nameof(ChatMessageVM.IsFlyoutOpen), vm => vm.IsFlyoutOpen),
        ("highlighted", nameof(ChatMessageVM.IsHighlighted), vm => vm.IsHighlighted),
        ("system", nameof(ChatMessageVM.IsSystem), vm => vm.IsSystem),
        ("mentioned", nameof(ChatMessageVM.IsMentioningMe), vm => vm.IsMentioningMe),
        ("has-album", nameof(ChatMessageVM.HasAlbum), vm => vm.HasAlbum),
        ("media-lead", nameof(ChatMessageVM.IsMediaLead), vm => vm.IsMediaLead),
        ("media-end", nameof(ChatMessageVM.IsMediaEnd), vm => vm.IsMediaEnd),
        ("media-only", nameof(ChatMessageVM.IsMediaOnly), vm => vm.IsMediaOnly),
        ("has-reactions", nameof(ChatMessageVM.HasReactions), vm => vm.HasReactions),
        ("pinned", nameof(ChatMessageVM.IsPinned), vm => vm.IsPinned),
        ("blocked", nameof(ChatMessageVM.IsFromBlocked), vm => vm.IsFromBlocked),
        ("blocked-end", nameof(ChatMessageVM.IsBlockedRunEnd), vm => vm.IsBlockedRunEnd),
    ];

    // The avatar has its own theme (ChatThemes), which sees only the avatar, so it gets these classes too
    private static readonly Dictionary<string, int[]> RootClassesByProperty = RootClasses
        .Select((entry, index) => (entry.Property, index))
        .GroupBy(entry => entry.Property)
        .ToDictionary(group => group.Key, group => group.Select(entry => entry.index).ToArray());

    // The message whose changes the classes follow: only while the row is in the visual tree
    private ChatMessageVM? _followed;

    public ChatMessageControl()
    {
        InitializeComponent();

        // On the way down, so the link under the pointer is known before the flyout opens
        AddHandler(ContextRequestedEvent, OnContextRequested, RoutingStrategies.Tunnel);
        NameTextBlock.AddHandler(TappedEvent, OnNameTapped, handledEventsToo: true);
        // The marks of a message on its way, also the one drawn on the album, are heard here
        AddHandler(ChatMessageMeta.SendStatusClickEvent, OnSendStatusClick);

        this.WhenActivated(disposables =>
        {
            ViewModel!.Menu.CloseInteraction.RegisterHandler(async interaction =>
            {
                MessageView.ContextFlyout?.Hide();
                
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);
            
            ViewModel!.Menu.CopyTextInteraction.RegisterHandler(async interaction =>
            {
                await ClipboardAccess.SetTextAsync(this, interaction.Input);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            ViewModel!.Menu.CopyImageInteraction.RegisterHandler(async interaction =>
            {
                bool copied = false;
                try
                {
                    using var bitmap = await interaction.Input.LoadOriginalBitmapAsync();
                    if (bitmap != null)
                        copied = await ClipboardAccess.SetBitmapAsync(this, bitmap);
                }
                catch (Exception)
                {
                    // Loading and platform clipboard failures are reported together below.
                }

                if (!copied)
                    await MessageBoxInteraction.ShowAsync(new MessageBoxVM(Icon.Error, Buttons.Ok,
                        Strings.Get("chat.image.copyFailed"), Strings.Get("chat.menu.copyImage")), this);

                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            ViewModel!.Menu.SaveImageInteraction.RegisterHandler(async interaction =>
            {
                try
                {
                    var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
                    if (storage != null)
                    {
                        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
                        {
                            Title = Strings.Get("chat.menu.saveFileAs"),
                            SuggestedFileName = interaction.Input.Image.FileName,
                            ShowOverwritePrompt = true
                        });
                        if (file != null)
                        {
                            await using var target = await file.OpenWriteAsync();
                            await interaction.Input.SaveOriginalAsync(target);
                        }
                    }
                }
                catch (Exception)
                {
                    await MessageBoxInteraction.ShowAsync(new MessageBoxVM(Icon.Error, Buttons.Ok,
                        Strings.Get("chat.image.saveFailed"), Strings.Get("chat.menu.saveFileAs")), this);
                }

                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);
        });
    }

    // Views are recycled while scrolling, so the flag lives in the view model and is cleared on the first play
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (this.IsAttachedToVisualTree())
            Follow(DataContext as ChatMessageVM);

        if (DataContext is ChatMessageVM vm && vm.TakeLiveArrival())
        {
            // A new message fades in while rising into its place from slightly below
            Presence.Play(this, AppearEffect.Rise);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Follow(DataContext as ChatMessageVM);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Follow(null);
    }

    private void Follow(ChatMessageVM? vm)
    {
        if (_followed != vm)
        {
            if (_followed != null)
                _followed.PropertyChanged -= OnMessagePropertyChanged;
            _followed = vm;
            if (vm != null)
                vm.PropertyChanged += OnMessagePropertyChanged;
        }

        if (vm != null)
            for (int i = 0; i < RootClasses.Length; i++)
                ApplyRootClass(vm, i);
    }

    private void OnMessagePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not ChatMessageVM vm || vm != _followed)
            return;

        if (string.IsNullOrEmpty(e.PropertyName))
        {
            for (int i = 0; i < RootClasses.Length; i++)
                ApplyRootClass(vm, i);
        }
        else if (RootClassesByProperty.TryGetValue(e.PropertyName, out var indices))
        {
            foreach (var i in indices)
                ApplyRootClass(vm, i);
        }
    }

    private void ApplyRootClass(ChatMessageVM vm, int index)
    {
        var (name, _, has) = RootClasses[index];
        Root.Classes.Set(name, has(vm));
    }

    private void OnAvatarTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is ChatMessageVM vm)
        {
            vm.OpenSenderProfile();
            e.Handled = true;
        }
    }

    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (DataContext is ChatMessageVM vm)
        {
            if (vm.IsSystem) { e.Handled = true; return; }
            if (ChatUserMenu.TryOpenContext(vm, SenderAvatar, NameTextBlock, MessageTextBlock, e))
                return;

            vm.Menu.CopyImageTarget = (e.Source as Visual)?.GetSelfAndVisualAncestors()
                .OfType<Control>().Select(control => control.DataContext).OfType<ChatImageVM>().FirstOrDefault();
            vm.Menu.ContextFile = (e.Source as Visual)?.GetSelfAndVisualAncestors()
                .OfType<Control>().Select(control => control.DataContext).OfType<ChatFileVM>().FirstOrDefault();

            vm.Menu.CopyLinkText = e.TryGetPosition(MessageTextBlock, out var position)
                ? ChatMessageText.GetLinkAt(MessageTextBlock, position)
                : null;
        }
    }

    private void OnNameTapped(object? sender, TappedEventArgs e)
    {
        if (NameTextBlock.SelectionStart != NameTextBlock.SelectionEnd)
            return;

        if (DataContext is ChatMessageVM vm)
        {
            ChatUserMenu.Open(NameTextBlock, vm, vm.Message.SenderUserId, vm.SenderName, vm.IsSenderDeleted);
            e.Handled = true;
        }
    }

    // A direct chat names the time it was read; asked for only when someone looks
    private void OnReceiptPointerEntered(object? sender, PointerEventArgs e) =>
        (DataContext as ChatMessageVM)?.Delivery.LoadReadTime();

    // The red mark of a message that did not go opens its menu, with what can be done about it
    private void OnSendStatusClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ChatMessageVM { IsSendFailed: true })
            ContextFlyout?.ShowAt(this);
        e.Handled = true;
    }

    private void FlyoutBase_OnOpening(object? sender, EventArgs e)
    {
        // Most realized messages never open a menu. Build its controls and bindings only
        // when requested, instead of doing this work for every row during chat layout.
        if (sender is Flyout { Content: null } flyout)
            flyout.Content = new ChatMessageFlyout();
    }

    private void FlyoutBase_OnOpened(object? sender, EventArgs e)
    {
        if (DataContext is not ChatMessageVM vm)
            return;

        vm.IsFlyoutOpen = true;

        // A selection over several messages is copied whole from any of them
        if (this.FindAncestorOfType<ChatSessionControl>()?.Selection is { HasSelection: true } selection)
        {
            vm.Menu.SetCopyText(selection.GetText(), true);
            return;
        }

        int savedStart = MessageTextBlock.SelectionStart;
        int savedEnd = MessageTextBlock.SelectionEnd;
        
        bool hasSelection = MessageTextBlock.SelectionStart != MessageTextBlock.SelectionEnd;
        // The text block holds runs when the message has links, so its own Text may be empty
        string? fullText = ChatMessageText.GetText(MessageTextBlock);

        if (string.IsNullOrEmpty(fullText))
        {
            vm.Menu.SetCopyText(null, false);
            return;
        }

        string textToSend;

        if (hasSelection)
        {
            int start = Math.Min((int)MessageTextBlock.SelectionStart, (int)MessageTextBlock.SelectionEnd);
            int end = Math.Max((int)MessageTextBlock.SelectionStart, (int)MessageTextBlock.SelectionEnd);

            textToSend = fullText.Substring(start, end - start);
        }
        else
        {
            textToSend = fullText;
        }

        vm.Menu.SetCopyText(textToSend, hasSelection);

        Dispatcher.UIThread.Post(() =>
        {
            MessageTextBlock.Focus();
            MessageTextBlock.SelectionStart = savedStart;
            MessageTextBlock.SelectionEnd = savedEnd;
        }, DispatcherPriority.Background);
    }
    
    private void FlyoutBase_OnClosed(object? sender, EventArgs e)
    {
        if (DataContext is ChatMessageVM vm)
        {
            vm.IsFlyoutOpen = false;
        }
    }
}
