using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Layout;
using Client.ViewModels.Sessions.Chat;

namespace Client.Mobile.Views.Sessions.Chat;

/// <summary>
/// The picker of any emoji for the message of the open menu in <see cref="ChatView"/>. Its search field
/// opens the keyboard, which is drawn over the popup, so the picker moves up above the keyboard.
/// </summary>
internal sealed class ChatEmojiPickerController
{
    // How far the picker keeps from the keyboard and from the top of the screen
    private const double KeyboardMargin = 8;

    private readonly ChatView _view;
    private readonly Client.Core.Chat.RecentEmoji _recentEmoji = new();
    private Flyout? _flyout;
    private IInputPane? _inputPane;

    /// <param name="message">The message of the open menu, if one is open.</param>
    public ChatEmojiPickerController(ChatView view, Func<ChatMessageVM?> message)
    {
        _view = view;
        var picker = view.AllEmoji;

        // Choosing one closes the picker and the menu
        picker.EmojiPicked += async (_, e) =>
        {
            if (message() is not { Reactions.CanReact: true } target)
                return;
            e.Accepted = true;
            _flyout?.Hide();
            await target.Reactions.ChooseAsync(e.Entry.Text);
        };
        picker.CloseRequested += (_, _) => _flyout?.Hide();
    }

    /// <summary>Called when the flyout of the picker opens; the flyout is the sender.</summary>
    public void OnOpened(object? sender)
    {
        _flyout = sender as Flyout;
        if (_flyout != null)
        {
            _flyout.Closed -= OnClosed;
            _flyout.Closed += OnClosed;
        }

        _inputPane = TopLevel.GetTopLevel(_view)?.InputPane;
        if (_inputPane != null)
            _inputPane.StateChanged += OnInputPaneChanged;

        _view.AllEmoji.Open(_recentEmoji);
        FitAboveKeyboard(_inputPane is { State: InputPaneState.Open } pane ? pane.OccludedRect.Y : null);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_inputPane != null)
            _inputPane.StateChanged -= OnInputPaneChanged;
        _inputPane = null;
        FitAboveKeyboard(null);
    }

    private void OnInputPaneChanged(object? sender, InputPaneStateEventArgs e) =>
        FitAboveKeyboard(e.NewState == InputPaneState.Open ? e.EndRect.Y : null);

    private void FitAboveKeyboard(double? keyboardTop)
    {
        if (_flyout is not { } flyout)
            return;

        var picker = _view.AllEmoji;
        var popup = flyout.Popup;
        if (keyboardTop is not { } bottomLimit || TopLevel.GetTopLevel(picker) is not { } topLevel
            || picker.TranslatePoint(default, topLevel) is not { } shownTop)
        {
            popup.VerticalOffset = 0;
            picker.ClearValue(Layoutable.MaxHeightProperty);
            return;
        }

        // Where the picker is without the shift, and the room between the top of the screen and the keyboard
        var top = shownTop.Y - popup.VerticalOffset;
        var topLimit = (topLevel.InsetsManager?.SafeAreaPadding.Top ?? 0) + KeyboardMargin;
        bottomLimit -= KeyboardMargin;

        var height = Math.Max(0, Math.Min(picker.Height, bottomLimit - topLimit));
        picker.MaxHeight = height;
        // Up only, and never past the top of the screen
        popup.VerticalOffset = Math.Max(topLimit - top, Math.Min(0, bottomLimit - (top + height)));
    }
}
