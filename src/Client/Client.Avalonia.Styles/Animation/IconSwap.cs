using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using KeyframeAnimation = global::Avalonia.Animation.Animation;

namespace Client.Avalonia.Styles.Animation;

/// <summary>
/// A short pop for an icon that shows a state the user toggles: microphone, sound, camera.
/// <c>anim:IconSwap.Animate="True"</c> on an <see cref="Image"/> plays it when its picture changes,
/// and on any control when it is shown again, for the pairs of icons of which one is visible at a time.
/// <para>
/// Unlike <see cref="Presence"/> nothing is played when the icon enters the view with the rest of
/// it: the bindings settle within the first frame after the control has entered the tree, and only
/// later changes count, so a list or a panel that opens does not make all its marks pop at once.
/// </para>
/// </summary>
public static class IconSwap
{
    // What the icon starts from and how far past its size it swings before it settles
    private const double StartScale = 0.6;
    private const double OvershootScale = 1.12;
    // The part of the duration the icon takes to swing past its size
    private const double OvershootCue = 0.6;

    public static readonly AttachedProperty<bool> AnimateProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("Animate", typeof(IconSwap));

    // Whether the control has been in the tree long enough for its changes to be the user's
    private static readonly AttachedProperty<bool> IsArmedProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsArmed", typeof(IconSwap));

    // The pop that is being played, to stop it when another one starts
    private static readonly AttachedProperty<CancellationTokenSource?> RunProperty =
        AvaloniaProperty.RegisterAttached<Control, CancellationTokenSource?>("Run", typeof(IconSwap));

    static IconSwap()
    {
        AnimateProperty.Changed.AddClassHandler<Control>((control, e) =>
        {
            control.AttachedToVisualTree -= OnAttachedToVisualTree;
            control.DetachedFromVisualTree -= OnDetachedFromVisualTree;
            control.SetValue(IsArmedProperty, false);

            if (e.NewValue is not true)
                return;

            control.AttachedToVisualTree += OnAttachedToVisualTree;
            control.DetachedFromVisualTree += OnDetachedFromVisualTree;
            if (TopLevel.GetTopLevel(control) != null)
                Arm(control);
        });

        Image.SourceProperty.Changed.AddClassHandler<Image>((image, _) => OnChanged(image));

        Visual.IsVisibleProperty.Changed.AddClassHandler<Control>((control, e) =>
        {
            if (e.NewValue is true)
                OnChanged(control);
        });
    }

    public static bool GetAnimate(Control control) => control.GetValue(AnimateProperty);
    public static void SetAnimate(Control control, bool value) => control.SetValue(AnimateProperty, value);

    private static void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Control control)
            Arm(control);
    }

    private static void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is not Control control)
            return;

        control.SetValue(IsArmedProperty, false);
        Stop(control);
    }

    // Armed after the frame in which the control was laid out with its first values
    private static void Arm(Control control)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (GetAnimate(control) && TopLevel.GetTopLevel(control) != null)
                control.SetValue(IsArmedProperty, true);
        }, DispatcherPriority.Background);
    }

    private static void OnChanged(Control control)
    {
        if (!control.GetValue(IsArmedProperty) || !control.IsVisible || !Motion.IsEnabled)
            return;

        Stop(control);

        var run = new CancellationTokenSource();
        control.SetValue(RunProperty, run);
        _ = BuildPop().RunAsync(control, run.Token);
    }

    private static void Stop(Control control)
    {
        if (control.GetValue(RunProperty) is not { } run)
            return;

        control.SetValue(RunProperty, null);
        run.Cancel();
        run.Dispose();
    }

    // Keyframes animate ScaleTransform properties, as in Presence: Avalonia has no keyframe animator
    // for RenderTransform itself and builds the transform on a control that has none
    private static KeyframeAnimation BuildPop()
    {
        return new KeyframeAnimation
        {
            Duration = Motion.Get(MotionDuration.Medium),
            Easing = Motion.Ease(MotionEase.Enter),
            FillMode = FillMode.None,
            Children =
            {
                Frame(0, StartScale),
                Frame(OvershootCue, OvershootScale),
                Frame(1, 1)
            }
        };
    }

    // Only the scale: the opacity of an icon belongs to the styles that dim it (disabled, away)
    private static KeyFrame Frame(double cue, double scale)
    {
        var frame = new KeyFrame { Cue = new Cue(cue) };
        frame.Setters.Add(new Setter(ScaleTransform.ScaleXProperty, scale));
        frame.Setters.Add(new Setter(ScaleTransform.ScaleYProperty, scale));
        return frame;
    }
}
