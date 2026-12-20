using System;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Client.Avalonia.Controls.Panels;
using Client.Avalonia.Localization;
using Client.Core.Settings;
using Client.Mobile.Platform;
using Client.ViewModels.Dialogs;
using Client.ViewModels.Sessions.Chat;
using Client.Views.Shared;
using Client.Views.Shared.Chat;
using ReactiveUI;
using Shared.Models.DataTransferObjects.ChatSession.Messages.Reactions;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.Mobile.Views.Sessions.Chat;

/// <summary>
/// The menu of a message in <see cref="ChatView"/>: a tap or a long press opens it, a double tap puts the
/// quick reaction instead. Also the page of who read a message or reacted to it, which the menu opens.
/// </summary>
internal sealed class ChatMessageMenuController
{
    // A press that stops the list while it still scrolls on is not a tap on a message
    private const long ScrollSettleMilliseconds = 150;

    private readonly ChatView _view;

    // What the open menu asks of the view; kept after the menu closes, since copying follows the close
    private readonly SerialDisposable _menuSubscriptions = new();

    private long _lastScrollTime;
    private bool _isPressDuringScroll;
    private CancellationTokenSource? _pendingTapMenu;
    private PointerType _tapPointerType = PointerType.Touch;
    // A finger is on the list and its release has not come yet
    private bool _isTouchDown;
    // The system took the finger, e.g. for the back gesture: there is no release, and the long press
    // that Avalonia keeps timing would open the menu of a message nobody is holding any more
    private bool _isTouchCanceled;
    // The long press has acted: lifting the finger must not also tap what is under it, such as a picture
    private bool _isHoldConsumed;

    public ChatMessageMenuController(ChatView view)
    {
        _view = view;
        var list = view.MessagesList;

        view.MessageMenu.Dismissed += () => TryCloseMenu();
        view.MessageDetailsPanel.CloseRequested += () => TryCloseMessageDetails();

        // A double tap on a message puts the reaction chosen in the settings, or takes it back
        list.AddHandler(InputElement.DoubleTappedEvent, OnMessageDoubleTapped);

        // A tap opens the menu of a message, and so does a long press, as the right button does with a mouse
        list.AddHandler(InputElement.TappedEvent, OnMessageTapped);
        list.AddHandler(Control.ContextRequestedEvent, OnMessageContextRequested);
        list.AddHandler(InputElement.PointerPressedEvent, OnMessagesPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        list.AddHandler(InputElement.PointerReleasedEvent, OnMessagesReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        list.AddHandler(InputElement.PointerCaptureLostEvent, OnMessagesCaptureLost, handledEventsToo: true);
        list.AddHandler(Control.ContextRequestedEvent, OnMessagesContextRequesting, RoutingStrategies.Tunnel, handledEventsToo: true);
        list.AddHandler(ScrollViewer.ScrollChangedEvent, (_, _) => _lastScrollTime = Environment.TickCount64);
    }

    private ActiveChatSessionVM? Chat => _view.DataContext as ActiveChatSessionVM;

    public bool IsOpen => _view.MessageMenu.IsOpen;

    /// <summary>The message of the open menu, if one is open.</summary>
    public ChatMessageVM? Message => _view.MessageMenu.DataContext as ChatMessageVM;

    /// <summary>Gives up a tap that still waits to open the menu.</summary>
    public void CancelPendingTap() => _pendingTapMenu?.Cancel();

    /// <summary>
    /// Closes the menu of a message when it is open.
    /// </summary>
    /// <returns>False when there was no menu to close.</returns>
    public bool TryCloseMenu()
    {
        var menu = _view.MessageMenu;
        if (!menu.IsOpen)
            return false;

        if (menu.DataContext is ChatMessageVM message)
            message.IsFlyoutOpen = false;

        menu.IsOpen = false;
        return true;
    }

    // The island of the menu opens to the whole chat, as in Telegram; the menu itself goes away
    public void OpenMessageDetails(bool reactions)
    {
        if (Message is not { } message)
            return;

        TryCloseMenu();
        _view.MessageDetailsPanel.ShowsReactions = reactions;
        _view.MessageDetailsPanel.DataContext = message;
        _view.MessageDetailsPage.IsVisible = true;
    }

    /// <summary>Closes the page of who read a message or reacted to it.</summary>
    /// <returns>False when it was not open.</returns>
    public bool TryCloseMessageDetails()
    {
        if (!_view.MessageDetailsPage.IsVisible)
            return false;

        _view.MessageDetailsPage.IsVisible = false;
        _view.MessageDetailsPanel.DataContext = null;
        return true;
    }

    public void SelectMessageText()
    {
        if (Message is not { } message || string.IsNullOrEmpty(message.Message.TextContent?.Text))
            return;
        TryCloseMenu();
        MobilePlatform.Current?.ShowSelectableText(message.Message.TextContent.Text);
    }

    private static ChatMessageVM? MessageOf(Visual? source) =>
        source?.GetSelfAndVisualAncestors().OfType<StyledElement>()
            .Select(element => element.DataContext).OfType<ChatMessageVM>().FirstOrDefault();

    private void OnMessageDoubleTapped(object? sender, TappedEventArgs e) => UiTask.Run(() => ReactQuicklyAsync(e));

    private async Task ReactQuicklyAsync(TappedEventArgs e)
    {
        var source = e.Source as Visual;
        // A double tap on what has a tap of its own, such as an image or a reaction, is two taps on it
        if (source?.GetSelfAndVisualAncestors().TakeWhile(visual => visual != _view.MessagesList)
                .Any(visual => visual is Button) == true)
            return;

        var message = MessageOf(source);
        if (message is not { IsSystem: false, Reactions.CanReact: true } || _view.QuickReaction is not { } quickReaction)
            return;

        // Cancel before awaiting the reaction preference so a slow read cannot open the tap menu.
        _pendingTapMenu?.Cancel();
        TryCloseMenu();
        e.Handled = true;
        var emoji = await quickReaction();
        message.Reactions.Toggle(ChatReactionEmoji.IsSupported(emoji) ? emoji : BehaviorSettings.DefaultQuickReaction);
    }

    private void OnMessageContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (OpenMessageMenu(e.Source as Visual))
            e.Handled = true;
    }

    private void OnMessagesPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Pointer.Type == PointerType.Touch)
        {
            _isTouchDown = true;
            _isTouchCanceled = false;
            _isHoldConsumed = false;
        }

        // DoubleTapped is raised on the second press. Cancel the first tap here too, before its
        // delay can resume while that second press is still being routed.
        _pendingTapMenu?.Cancel();
        _tapPointerType = e.Pointer.Type;
        _isPressDuringScroll = Environment.TickCount64 - _lastScrollTime < ScrollSettleMilliseconds;
    }

    private void OnMessagesReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Touch || !_isTouchDown)
            return;

        _isTouchDown = false;
        if (_isHoldConsumed)
        {
            _isHoldConsumed = false;
            e.Handled = true;
        }
    }

    // A release comes before the capture ends; a capture that ends without one was taken by the system
    private void OnMessagesCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Touch || !_isTouchDown)
            return;

        _isTouchDown = false;
        _isTouchCanceled = true;
    }

    // Before the message and the list act on a long press
    private void OnMessagesContextRequesting(object? sender, ContextRequestedEventArgs e)
    {
        if (_isTouchCanceled)
            e.Handled = true;
        else if (_isTouchDown)
            _isHoldConsumed = true;
    }

    // A tap on a message opens its menu. What has a tap of its own keeps it: a button, such as an image,
    // a file, a reaction or the quoted message, a link or a mention in the text, the avatar and the name
    private void OnMessageTapped(object? sender, TappedEventArgs e) => UiTask.Run(() => OpenMenuAfterTapAsync(e));

    private async Task OpenMenuAfterTapAsync(TappedEventArgs e)
    {
        if (e.Handled || _isPressDuringScroll || e.Source is not Visual source || _view.MessageMenu.IsOpen)
            return;

        var ancestors = source.GetSelfAndVisualAncestors().TakeWhile(visual => visual != _view.MessagesList).ToList();
        if (ancestors.Any(visual => visual is Button or TextBox or SelectableTextBlock))
            return;

        if (ancestors.OfType<TextBlock>().FirstOrDefault(block => ChatMessageText.GetBody(block) != null) is { } text)
        {
            var position = e.GetPosition(text);
            // The same reach as the text gives a finger, or a tap beside a link would open it and the menu too
            if (ChatMessageText.GetLinkAt(text, position, ChatMessageText.TouchReach) != null
                || ChatMessageText.GetMentionAt(text, position, ChatMessageText.TouchReach) != null)
                return;
        }

        var message = ancestors.OfType<StyledElement>().Select(element => element.DataContext)
            .OfType<ChatMessageVM>().FirstOrDefault();
        if (message is not { IsSystem: false })
            return;

        e.Handled = true;
        _pendingTapMenu?.Cancel();

        // A second tap may follow for the quick reaction: the menu waits until it can no longer come
        var pending = _pendingTapMenu = new CancellationTokenSource();
        try
        {
            var wait = global::Avalonia.Application.Current?.PlatformSettings?.GetDoubleTapTime(_tapPointerType)
                ?? TimeSpan.FromMilliseconds(500);
            await Task.Delay(wait, pending.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (ReferenceEquals(_pendingTapMenu, pending))
                _pendingTapMenu = null;
            pending.Dispose();
        }

        if (TopLevel.GetTopLevel(source) == null || _view.MessageMenu.IsOpen)
            return;

        OpenMessageMenu(source);
    }

    /// <returns>Whether the source is in a message; a system message has no menu.</returns>
    private bool OpenMessageMenu(Visual? source)
    {
        var message = MessageOf(source);
        if (message == null)
            return false;
        if (message.IsSystem)
            return true;

        message.Menu.ContextFile = source?.GetSelfAndVisualAncestors().OfType<StyledElement>()
            .Select(element => element.DataContext).OfType<ChatFileVM>().FirstOrDefault();

        _pendingTapMenu?.Cancel();
        TryCloseMenu();
        var chat = Chat;

        // Every item closes the menu before it acts
        _menuSubscriptions.Disposable = new CompositeDisposable
        {
            message.Menu.CloseInteraction.RegisterHandler(interaction =>
            {
                TryCloseMenu();
                interaction.SetOutput(RxVoid.Default);
            }),
            message.Menu.CopyTextInteraction.RegisterHandler(async interaction =>
            {
                if (TopLevel.GetTopLevel(_view)?.Clipboard is { } clipboard)
                    await clipboard.SetTextAsync(interaction.Input);

                interaction.SetOutput(RxVoid.Default);
            }),
            message.Menu.SaveImageInteraction.RegisterHandler(async interaction =>
            {
                try
                {
                    await using var target = await _view.PickSaveTarget(interaction.Input.Image.FileName);
                    if (target != null)
                        await interaction.Input.SaveOriginalAsync(target);
                }
                catch (Exception)
                {
                    if (chat != null)
                        await chat.ShowMessageBox.Handle(new MessageBoxVM(Icon.Error, Buttons.Ok,
                            Strings.Get("chat.image.saveFailed"), Strings.Get("chat.menu.saveFileAs")));
                }
                interaction.SetOutput(RxVoid.Default);
            })
        };

        // There is no selection to copy on a phone: the whole text is copied
        var text = message.Message.TextContent?.Text;
        message.Menu.SetCopyText(string.IsNullOrEmpty(text) ? null : text, false);
        message.IsFlyoutOpen = true;

        // The menu shows the message where it is in the list
        var menu = _view.MessageMenu;
        var row = source?.GetSelfAndVisualAncestors().OfType<Control>()
            .FirstOrDefault(control => control.GetVisualParent() is MessageListPanel);
        if (row?.TransformToVisual(menu) is { } transform)
            menu.MessageBounds = new Rect(row.Bounds.Size).TransformToAABB(transform);

        // Drawn as in the list: a bubble when the chat shows bubbles
        ChatBubble.SetIsLayout(_view.MenuMessage, chat?.IsBubbleLayout == true);
        menu.DataContext = message;
        menu.IsOpen = true;
        return true;
    }
}
