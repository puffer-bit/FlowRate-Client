using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Client.Avalonia.Controls.Panels;
using Client.Avalonia.Styles.Animation;
using Client.Mobile.Platform;
using Client.Mobile.Views.Common;
using Client.ViewModels.Sessions.Chat;
using Client.Views.Shared;

namespace Client.Mobile.Views.Sessions.Chat;

/// <summary>
/// A message of <see cref="ChatView"/> swiped to the left is replied to: the row follows the finger, an
/// icon grows beside it, and the row springs back when the finger lets go.
/// </summary>
internal sealed class ChatReplySwipeController
{
    // How far a message is swiped before letting go replies to it, and how far it goes at most
    private const double ReplySwipeDistance = 64;
    private const double ReplySwipeMax = 110;

    private readonly ChatView _view;
    private readonly Func<bool> _canStart;
    private readonly ScaleTransform _replyIconScale = new();

    private Control? _swipedRow;
    private ChatMessageVM? _swipedMessage;
    private TranslateTransform? _swipeShift;
    private bool _isReplyArmed;

    /// <param name="canStart">Whether a swipe may start now; not while the menu of a message is open.</param>
    public ChatReplySwipeController(ChatView view, Func<bool> canStart)
    {
        _view = view;
        _canStart = canStart;
        _ = new DragGesture(view.MessagesList, Orientation.Horizontal)
        {
            CanStart = (source, offset) => offset < 0 && Begin(source),
            Moved = Move,
            Ended = (_, _) => End()
        };
    }

    // The row of the pressed message, which a swipe moves
    private bool Begin(Visual? source)
    {
        if (_view.DataContext is not ActiveChatSessionVM || !_canStart())
            return false;

        var row = source?.GetSelfAndVisualAncestors().OfType<Control>()
            .FirstOrDefault(control => control.GetVisualParent() is MessageListPanel);
        if (row?.DataContext is not ChatMessageVM { CanReply: true } message)
            return false;

        _swipedRow = row;
        _swipedMessage = message;
        _isReplyArmed = false;
        _swipeShift = new TranslateTransform();
        row.RenderTransform = _swipeShift;

        // The icon stands beside the middle of the message
        var list = _view.MessagesList;
        var icon = _view.ReplySwipeIcon;
        var middle = row.TranslatePoint(new Point(0, row.Bounds.Height / 2), list)?.Y ?? 0;
        var top = Math.Clamp(middle - icon.Height / 2, 0, Math.Max(0, list.Bounds.Height - icon.Height));
        icon.Margin = new Thickness(0, top, 12, 0);
        icon.RenderTransform = _replyIconScale;
        return true;
    }

    private void Move(double offset)
    {
        if (_swipeShift == null)
            return;

        // Past the point of a reply the message follows the finger less and less
        var distance = Math.Max(0, -offset);
        var shift = distance <= ReplySwipeDistance
            ? distance
            : Math.Min(ReplySwipeMax, ReplySwipeDistance + (distance - ReplySwipeDistance) * 0.3);
        _swipeShift.X = -shift;

        var progress = Math.Min(1, shift / ReplySwipeDistance);
        _view.ReplySwipeIcon.Opacity = progress;
        _replyIconScale.ScaleX = _replyIconScale.ScaleY = 0.6 + 0.4 * progress;

        // Felt once when letting go would reply, and undone by going back
        var isArmed = shift >= ReplySwipeDistance;
        if (isArmed && !_isReplyArmed)
            MobilePlatform.Current?.HapticTick();
        _isReplyArmed = isArmed;
    }

    private void End() => UiTask.Run(EndAsync);

    private async Task EndAsync()
    {
        if (_swipedRow is not { } row || _swipeShift is not { } shift)
            return;

        if (_isReplyArmed)
            _swipedMessage?.StartReply();

        _swipedRow = null;
        _swipedMessage = null;
        _swipeShift = null;
        _isReplyArmed = false;

        // The message springs back to its place
        var icon = _view.ReplySwipeIcon;
        var from = shift.X;
        var opacity = icon.Opacity;
        await DragGesture.Animate(row, Motion.Get(MotionDuration.Short), progress =>
        {
            shift.X = from * (1 - progress);
            if (_swipeShift == null)
                icon.Opacity = opacity * (1 - progress);
        });

        if (ReferenceEquals(row.RenderTransform, shift))
            row.RenderTransform = null;
    }
}
