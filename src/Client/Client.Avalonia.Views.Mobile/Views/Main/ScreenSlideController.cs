using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media;
using Client.Avalonia.Styles.Animation;
using Client.Views.Shared;

namespace Client.Mobile.Views.Main;

/// <summary>
/// A session comes in from the right over the home screen of <see cref="MainView"/>, and goes back out
/// to the right; from where a swipe left it, too. The home screen is hidden while the session covers it.
/// </summary>
internal sealed class ScreenSlideController
{
    private readonly Control _home;
    private readonly Control _screen;
    private readonly Control _root;
    private readonly Action _hidden;

    // Moves the open session sideways while it comes in or goes out
    private readonly TranslateTransform _shift = new();
    private CancellationTokenSource? _slide;

    /// <param name="hidden">Called once the session is off the screen, to let go of what it showed.</param>
    public ScreenSlideController(Control home, Control screen, Control root, Action hidden)
    {
        _home = home;
        _screen = screen;
        _root = root;
        _hidden = hidden;
        screen.RenderTransform = _shift;
    }

    /// <summary>Whether a session is on the screen, or on its way there.</summary>
    public bool IsShown { get; private set; }

    public void Show()
    {
        if (IsShown)
            return;

        IsShown = true;
        Slide(show: true);
    }

    /// <summary>The session slides away with what it showed, and is let go once it is off the screen.</summary>
    public void Hide()
    {
        if (!IsShown)
            return;

        IsShown = false;
        Slide(show: false);
    }

    private void Slide(bool show) => UiTask.Run(() => SlideAsync(show));

    private async Task SlideAsync(bool show)
    {
        // A slide the other way that is still running turns around from where it got to
        var current = _shift.X;
        _slide?.Cancel();
        var slide = _slide = new CancellationTokenSource();
        var width = _root.Bounds.Width;

        _home.IsVisible = true;
        if (show && !_screen.IsVisible)
            current = width;
        _screen.IsVisible = true;
        _shift.X = current;

        var target = show ? 0 : width;
        var duration = Motion.Get(MotionDuration.Long);
        if (duration > TimeSpan.Zero && width > 0 && current != target
            && TopLevel.GetTopLevel(_root) is { } topLevel)
        {
            // Moved frame by frame here rather than by an animation: an animation lets go of its value
            // when it ends, and the screen would jump back to where it started for a frame
            var ease = Motion.Ease(MotionEase.Standard);
            var finished = new TaskCompletionSource();
            TimeSpan? start = null;
            void Step(TimeSpan time)
            {
                if (slide.IsCancellationRequested)
                {
                    finished.TrySetResult();
                    return;
                }

                start ??= time;
                var progress = Math.Clamp((time - start.Value) / duration, 0, 1);
                _shift.X = current + (target - current) * ease.Ease(progress);
                if (progress < 1)
                    topLevel.RequestAnimationFrame(Step);
                else
                    finished.TrySetResult();
            }

            topLevel.RequestAnimationFrame(Step);
            await finished.Task;
            if (slide.IsCancellationRequested)
                return;
        }

        _shift.X = 0;
        if (show)
        {
            _home.IsVisible = false;
            return;
        }

        _screen.IsVisible = false;
        _hidden();
    }
}
