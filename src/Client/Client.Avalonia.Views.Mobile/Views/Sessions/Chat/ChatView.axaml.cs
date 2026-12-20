using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Client.Avalonia.Localization;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Client.Avalonia.Controls.Panels;
using Client.Avalonia.Styles.Animation;
using Client.Avalonia.Controls.Images;
using Client.Core.Settings;
using Client.Services;
using Client.ViewModels.Sessions.Chat;
using Client.ViewModels.Dialogs;
using Client.Mobile.Platform;
using Client.Mobile.Views.Common;
using ReactiveUI;
using Shared.Models.DataTransferObjects.ChatSession.Messages.Reactions;
using RxVoid = ReactiveUI.Primitives.RxVoid;
using Client.Views.Shared.Chat;

namespace Client.Mobile.Views.Sessions.Chat;

/// <summary>
/// A chat on the whole screen. The view is one for every chat: it follows the chat it is given, asks
/// for older messages near the top, follows new messages while the user reads the end and reports how
/// far the end is. Holding the rows in place is the work of <see cref="MessageListPanel"/>.
/// </summary>
public partial class ChatView : UserControl
{
    // A tap on an attachment opens what is done to it; its remove button does its own
    private void OnAttachmentTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control card || e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) != null)
            return;

        e.Handled = true;
        if (PopupMenus.GetContextMenu(card) is { } menu)
            PopupMenus.Show(card, menu);
    }

    private void OnDetachClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ChatAttachmentVM attachment } && DataContext is ActiveChatSessionVM chat)
            chat.Composer.RemoveAttachmentCommand.Execute(attachment).Subscribe();
    }

    // Chats outlive the view, so the subscriptions to one end as soon as another one is shown
    private readonly SerialDisposable _chatSubscriptions = new();

    private readonly ChatScrollController _scroll;
    private readonly ChatMessageMenuController _menu;
    private readonly ChatEmojiPickerController _emojiPicker;
    private ChatMentionPickerVM? _mentionPicker;

    /// <summary>Gives the reaction a double tap puts on a message; set by the root view.</summary>
    public Func<Task<string>>? QuickReaction { get; set; }

    public ChatView()
    {
        InitializeComponent();

        // A message swiped to the left is replied to; the swipe comes first, before the taps of the menu
        _ = new ChatReplySwipeController(this, canStart: () => _menu?.IsOpen != true);
        _menu = new ChatMessageMenuController(this);
        _emojiPicker = new ChatEmojiPickerController(this, () => _menu.Message);
        _scroll = new ChatScrollController(MessagesList, () => Chat);
        ViewersPanel.CloseRequested += () => TryCloseViewers();

        // The mention list follows the word at the caret
        MessageInput.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty || e.Property == TextBox.CaretIndexProperty)
                UpdateMentionPicker();
        };
        MessageInput.GotFocus += (_, _) => UpdateMentionPicker();
        MessageInput.LostFocus += (_, _) => Chat?.Composer.MentionPicker.Close();
        DetachedFromVisualTree += (_, _) => OnLeft();
        DataContextChanged += (_, _) =>
        {
            _mentionPicker?.Close();
            _mentionPicker = Chat?.Composer.MentionPicker;
        };
    }

    // The root view hides the chat rather than taking it out of the tree
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && !IsVisible)
            OnLeft();
    }

    private void OnLeft()
    {
        Chat?.Composer.MentionPicker.Close();
        _menu.CancelPendingTap();
    }

    /// <summary>
    /// Shows the newest message of the chat; for the chat that was shown last and is opened again.
    /// </summary>
    public void ScrollToNewest() => _scroll.ScrollToEnd();

    /// <summary>
    /// Raised by the back button of the header.
    /// </summary>
    public event Action? BackRequested;

    /// <summary>
    /// Takes the menu of a message out of the chat, for the root view to show it over the whole screen.
    /// The chat keeps opening and closing it.
    /// </summary>
    public Control DetachMessageMenu()
    {
        (MessageMenu.Parent as Panel)?.Children.Remove(MessageMenu);
        return MessageMenu;
    }

    private void OpenChatDetails()
    {
        if (Chat?.StatusBar is { } statusBar)
        {
            if (statusBar.IsDirect)
                statusBar.OpenInfoCommand.Execute().Subscribe();
            else
                statusBar.Viewers?.Open();
        }
    }

    private void OnViewersClick(object? sender, RoutedEventArgs e) => Chat?.StatusBar.Viewers?.Open();

    private void OnPinsClick(object? sender, RoutedEventArgs e)
    {
        if (Chat is { } chat)
            chat.StatusBar.IsPinsOpen = true;
    }

    public bool TryCloseViewers()
    {
        if (Chat?.StatusBar.Viewers is not { IsOpen: true } viewers)
            return false;

        viewers.Close();
        return true;
    }

    private void OnChatTitleClick(object? sender, RoutedEventArgs e) => OpenChatDetails();

    private void OnChatTitleTapped(object? sender, TappedEventArgs e) => OpenChatDetails();

    private ActiveChatSessionVM? Chat => DataContext as ActiveChatSessionVM;

    private void UpdateMentionPicker()
    {
        if (MessageInput.IsFocused)
            Chat?.Composer.MentionPicker.Update(MessageInput.Text, MessageInput.CaretIndex);
        else
            Chat?.Composer.MentionPicker.Close();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _menu.CancelPendingTap();

        // The menu and the page of a message are about a message of the chat that was shown
        TryCloseMenu();
        TryCloseMessageDetails();
        _chatSubscriptions.Disposable = Chat is { } chat ? Follow(chat) : null;
    }

    /// <summary>
    /// Closes the menu of a message when it is open.
    /// </summary>
    /// <returns>False when there was no menu to close.</returns>
    public bool TryCloseMenu() => _menu.TryCloseMenu();

    /// <summary>Closes the page of who read a message or reacted to it.</summary>
    /// <returns>False when it was not open.</returns>
    public bool TryCloseMessageDetails() => _menu.TryCloseMessageDetails();

    private void OnEmojiPickerOpened(object? sender, EventArgs e) => _emojiPicker.OnOpened(sender);

    private void OnReadersExpandClick(object? sender, RoutedEventArgs e) => _menu.OpenMessageDetails(false);

    private void OnReactionsExpandClick(object? sender, RoutedEventArgs e) => _menu.OpenMessageDetails(true);

    // A tap on a reader of an own message: the same menu as on an author in the chat
    private void OnReaderPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is Control row)
            ChatUserMenu.OpenForReader(row, e, () => TryCloseMenu());
    }

    private void OnSelectMessageTextClick(object? sender, RoutedEventArgs e) => _menu.SelectMessageText();

    private void OnImageViewerLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is Grid viewer)
            ImageViewerSwipe.Attach(viewer, () => Chat?.CloseImageViewer());
    }

    private CompositeDisposable Follow(ActiveChatSessionVM chat)
    {
        var subscriptions = new CompositeDisposable
        {
            Disposable.Create(() => chat.StatusBar.Viewers?.Close()),
            chat.ScrollToEndInteraction.RegisterHandler(interaction =>
            {
                _scroll.ScrollToEnd();
                interaction.SetOutput(RxVoid.Default);
            }),
            chat.ScrollToMessageIndexInteraction.RegisterHandler(interaction =>
            {
                _scroll.ScrollIndexToCenter(interaction.Input);
                interaction.SetOutput(RxVoid.Default);
            }),
            chat.Composer.PickAttachmentFiles.RegisterHandler(async interaction =>
                interaction.SetOutput(await PickFiles())),
            chat.PickFileSaveTarget.RegisterHandler(async interaction =>
                interaction.SetOutput(await PickSaveTarget(interaction.Input))),
            chat.OpenFileInteraction.RegisterHandler(async interaction =>
                interaction.SetOutput(await ChatFileLauncher.OpenAsync(this, interaction.Input)))
        };

        // The viewer of an image is made anew for each image; saving asks this view where to
        var viewerSubscription = new SerialDisposable();
        subscriptions.Add(viewerSubscription);
        subscriptions.Add(chat.WatchProperty(nameof(ActiveChatSessionVM.ImageViewer), x => x.ImageViewer)
            .Subscribe(viewer => viewerSubscription.Disposable = viewer?.PickSaveTarget.RegisterHandler(
                async interaction => interaction.SetOutput(await PickSaveTarget(interaction.Input)))));

        void FocusMention() => Dispatcher.UIThread.Post(() =>
        {
            MessageInput.Focus();
            MessageInput.CaretIndex = MessageInput.Text?.Length ?? 0;
            MessageInput.SelectionStart = MessageInput.SelectionEnd = MessageInput.CaretIndex;
        }, DispatcherPriority.Background);
        chat.Composer.MentionInserted += FocusMention;
        subscriptions.Add(Disposable.Create(() => chat.Composer.MentionInserted -= FocusMention));

        // Choosing Reply moves the caret to the input so the answer can be typed right away
        subscriptions.Add(chat.Composer.WatchProperty(nameof(ChatComposerVM.ReplyPreview), x => x.ReplyPreview)
            .Skip(1)
            .Where(reply => reply != null)
            .Subscribe(_ => Dispatcher.UIThread.Post(() => MessageInput.Focus(), DispatcherPriority.Background)));

        // Choosing Edit puts the text into the input; the caret goes after it
        subscriptions.Add(chat.Composer.WatchProperty(nameof(ChatComposerVM.EditMessage), x => x.EditMessage)
            .Skip(1)
            .Where(edited => edited != null)
            .Subscribe(_ => Dispatcher.UIThread.Post(() =>
            {
                MessageInput.Focus();
                MessageInput.CaretIndex = MessageInput.Text?.Length ?? 0;
            }, DispatcherPriority.Background)));

        subscriptions.Add(_scroll.Follow(chat));

        // A chat opens at its newest message
        _scroll.ScrollToEnd();

        return subscriptions;
    }


    /// <summary>Closes the pinned messages panel before Back leaves the chat.</summary>
    public bool TryClosePinnedMessages()
    {
        if (Chat?.StatusBar.IsPinsOpen != true) return false;
        Chat.StatusBar.IsPinsOpen = false;
        return true;
    }

    /// <summary>Closes the image opened over the chat, if one is.</summary>
    public bool TryCloseImageViewer()
    {
        if (Chat is not { IsImageViewerOpen: true } chat)
            return false;

        chat.CloseImageViewer();
        return true;
    }

    private async Task<IReadOnlyList<PickedFile>> PickFiles()
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage == null)
            return [];

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = true,
            // The system picker takes one filter: any file, pictures among them
            FileTypeFilter = [PickedFiles.AnyFileType(Strings.Get("chat.attach.filter.all"))]
        });

        // The files stay open: they are read when the message is sent
        return await PickedFiles.FromAsync(files);
    }

    internal async Task<Stream?> PickSaveTarget(string fileName)
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage == null)
            return null;

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions { SuggestedFileName = fileName });
        return file == null ? null : await file.OpenWriteAsync();
    }


    private void OnBackClick(object? sender, RoutedEventArgs e) => BackRequested?.Invoke();

    private void OnMentionPointerEntered(object? sender, PointerEventArgs e)
    {
        if (Chat?.Composer.MentionPicker is { } picker && sender is Button { DataContext: ChatMentionSuggestionVM suggestion })
            picker.SelectSuggestion(suggestion);
    }

    private void OnMentionClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ActiveChatSessionVM { Composer.MentionPicker: var picker }
            || sender is not Button { DataContext: ChatMentionSuggestionVM suggestion }
            || picker.Complete(MessageInput.Text, MessageInput.CaretIndex, suggestion) is not { } completed)
            return;

        MessageInput.SelectAll();
        MessageInput.SelectedText = completed.Text;
        MessageInput.CaretIndex = completed.CaretIndex;
    }
}
