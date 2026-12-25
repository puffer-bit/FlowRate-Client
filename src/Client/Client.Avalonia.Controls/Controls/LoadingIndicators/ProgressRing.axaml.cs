// Adapted from FluentAvalonia.ProgressRing (https://github.com/ymg2006/FluentAvalonia.ProgressRing),
// Copyright (c) 2022 ymg2006, MIT license. See THIRD-PARTY-NOTICES.md.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Client.Avalonia.Styles.Animation;

namespace Client.Avalonia.Controls.LoadingIndicators
{
    /// <summary>
    /// A control used to indicate the progress of an operation. It is drawn by <see cref="ProgressRingRenderer"/> on
    /// the render thread: an indeterminate ring keeps turning while the UI thread is busy, and turning costs the UI
    /// thread nothing. The track is drawn with <see cref="TemplatedControl.Background"/>, the arc with
    /// <see cref="TemplatedControl.Foreground"/>, both solid colors only, as wide as the left
    /// <see cref="TemplatedControl.BorderThickness"/>.
    /// </summary>
    [PseudoClasses(":preserveaspect", ":indeterminate", ShownState.PseudoClass)]
    public sealed class ProgressRing : RangeBase
    {
        public static readonly StyledProperty<bool> IsIndeterminateProperty =
            ProgressBar.IsIndeterminateProperty.AddOwner<ProgressRing>();

        public static readonly StyledProperty<bool> PreserveAspectProperty =
            AvaloniaProperty.Register<ProgressRing, bool>(nameof(PreserveAspect), true);

        public static readonly StyledProperty<double> ValueAngleProperty =
            AvaloniaProperty.Register<ProgressRing, double>(nameof(ValueAngle), 0);

        public static readonly StyledProperty<double> StartAngleProperty =
            AvaloniaProperty.Register<ProgressRing, double>(nameof(StartAngle), 0);

        public static readonly StyledProperty<double> EndAngleProperty =
            AvaloniaProperty.Register<ProgressRing, double>(nameof(EndAngle), 360);

        private CompositionCustomVisual? _visual;
        private ProgressRingRenderer.State? _sentState;

        public ProgressRing()
        {
            UpdatePseudoClasses(IsIndeterminate, PreserveAspect);
            // Turns only while :shown, so a hidden ring costs nothing
            ShownState.SetTrack(this, true);
            Classes.CollectionChanged += (_, _) => SendState();
        }

        public bool IsIndeterminate
        {
            get => GetValue(IsIndeterminateProperty);
            set => SetValue(IsIndeterminateProperty, value);
        }

        public bool PreserveAspect
        {
            get => GetValue(PreserveAspectProperty);
            set => SetValue(PreserveAspectProperty, value);
        }

        public double ValueAngle
        {
            get => GetValue(ValueAngleProperty);
            private set => SetValue(ValueAngleProperty, value);
        }

        public double StartAngle
        {
            get => GetValue(StartAngleProperty);
            set => SetValue(StartAngleProperty, value);
        }

        public double EndAngle
        {
            get => GetValue(EndAngleProperty);
            set => SetValue(EndAngleProperty, value);
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);

            if (ElementComposition.GetElementVisual(this)?.Compositor is not { } compositor)
                return;

            _visual = compositor.CreateCustomVisual(new ProgressRingRenderer());
            _visual.Size = new Vector(Bounds.Width, Bounds.Height);
            ElementComposition.SetElementChildVisual(this, _visual);
            _sentState = null;
            SendState();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);

            ElementComposition.SetElementChildVisual(this, null);
            _visual = null;
            _sentState = null;
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsIndeterminateProperty || change.Property == PreserveAspectProperty)
            {
                UpdatePseudoClasses(IsIndeterminate, PreserveAspect);
                SendState();
            }
            else if (change.Property == MinimumProperty || change.Property == MaximumProperty
                     || change.Property == ValueProperty || change.Property == EndAngleProperty)
            {
                UpdateValueAngle();
            }
            else if (change.Property == StartAngleProperty)
            {
                UpdateValueAngle();
                SendState();
            }
            else if (change.Property == BoundsProperty)
            {
                if (_visual != null)
                    _visual.Size = new Vector(Bounds.Width, Bounds.Height);
            }
            else if (change.Property == ValueAngleProperty || change.Property == ForegroundProperty
                     || change.Property == BackgroundProperty || change.Property == BorderThicknessProperty
                     || change.Property == IsEnabledProperty)
            {
                SendState();
            }
        }

        private void UpdatePseudoClasses(
            bool? isIndeterminate,
            bool? preserveAspect)
        {
            if (isIndeterminate.HasValue)
            {
                PseudoClasses.Set(":indeterminate", isIndeterminate.Value);
            }

            if (preserveAspect.HasValue)
            {
                PseudoClasses.Set(":preserveaspect", preserveAspect.Value);
            }
        }

        private void UpdateValueAngle()
        {
            var range = Maximum - Minimum;
            ValueAngle = range > 0 ? (Value - Minimum) * (EndAngle - StartAngle) / range : 0;
        }

        // Tells the renderer what to draw, once per change: the class handler fires on every pseudo-class,
        // :pointerover included
        private void SendState()
        {
            if (_visual == null)
                return;

            var isIndeterminate = IsIndeterminate;
            var state = new ProgressRingRenderer.State(
                ColorOf(Background),
                ColorOf(Foreground),
                BorderThickness.Left,
                PreserveAspect,
                // Its own IsEnabled stops it, not a disabled parent: a ring shows the work of a button or a form that
                // is disabled exactly while that work runs
                isIndeterminate && IsEnabled && Classes.Contains(ShownState.PseudoClass),
                StartAngle,
                // An indeterminate ring that does not turn shows its track only
                isIndeterminate ? 0 : ValueAngle);

            if (_sentState == state)
                return;

            _sentState = state;
            _visual.SendHandlerMessage(state);
        }

        private static Color? ColorOf(IBrush? brush)
        {
            if (brush is not ISolidColorBrush solid)
                return null;

            var color = solid.Color;
            return Color.FromArgb((byte)(color.A * solid.Opacity), color.R, color.G, color.B);
        }
    }
}
