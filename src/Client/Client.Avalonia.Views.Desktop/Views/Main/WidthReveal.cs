using System;
using Avalonia;
using Avalonia.Controls;
using Client.Avalonia.Styles.Animation;

namespace Client.Views.Main;

/// <summary>
/// Shows its child in full or folds it away sideways: the width it takes and its opacity follow
/// <see cref="IsRevealed"/> smoothly, so what stands after it slides along. Folded, it is left out of the layout.
/// The first value is taken as it is, without a motion: only a change seen on the screen is animated.
/// </summary>
internal sealed class WidthReveal : Decorator
{
    public static readonly StyledProperty<bool> IsRevealedProperty =
        AvaloniaProperty.Register<WidthReveal, bool>(nameof(IsRevealed), true);

    private double _progress = 1;
    private double _from;
    private double _to = 1;
    private TimeSpan? _start;
    private TimeSpan _duration;
    private bool _animating;

    static WidthReveal()
    {
        IsRevealedProperty.Changed.AddClassHandler<WidthReveal>((reveal, _) => reveal.OnRevealedChanged());
    }

    public WidthReveal()
    {
        // The folded part of the child is cut, not drawn over what follows
        ClipToBounds = true;
    }

    public bool IsRevealed
    {
        get => GetValue(IsRevealedProperty);
        set => SetValue(IsRevealedProperty, value);
    }

    private void OnRevealedChanged()
    {
        _to = IsRevealed ? 1 : 0;

        var top = TopLevel.GetTopLevel(this);
        _duration = Motion.Get(MotionDuration.Medium);
        if (top == null || !IsLoaded || _duration <= TimeSpan.Zero)
        {
            _animating = false;
            SetProgress(_to);
            return;
        }

        // From wherever it is now, even halfway the other way
        _from = _progress;
        _start = null;
        if (IsRevealed)
            IsVisible = true;

        if (_animating)
            return;

        _animating = true;
        top.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan time)
    {
        if (!_animating)
            return;

        _start ??= time;
        var done = Math.Clamp((time - _start.Value).TotalMilliseconds / _duration.TotalMilliseconds, 0, 1);
        var ease = Motion.Ease(_to > _from ? MotionEase.Enter : MotionEase.Exit);
        SetProgress(_from + (_to - _from) * ease.Ease(done));

        if (done < 1 && TopLevel.GetTopLevel(this) is { } top)
        {
            top.RequestAnimationFrame(OnFrame);
        }
        else
        {
            _animating = false;
            SetProgress(_to);
        }
    }

    private void SetProgress(double progress)
    {
        _progress = progress;
        Opacity = progress;
        IsVisible = progress > 0 || IsRevealed;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child == null)
            return default;

        // The child always gets its full width: it is cut, never squeezed
        Child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        var size = Child.DesiredSize;
        return new Size(size.Width * _progress, size.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Child?.Arrange(new Rect(0, 0, Child.DesiredSize.Width, finalSize.Height));
        return finalSize;
    }
}
