using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Client.Avalonia.Styles.Animation;

namespace Client.Views.Sessions.Hybrid;

/// <summary>
/// Faint snow that falls behind the tiles of the streams, in a winter build only: one made with the winter kit of
/// the application icons, which says so by its <c>IsWinterKit</c> resource (AppIcons/Headphones/Kit.axaml).
/// The flakes move only while the control is shown and animations are switched on; with animations off they
/// stay where they are. A timer moves them 30 times a second, slow enough flakes look smooth at that rate and
/// the backdrop is not redrawn at the rate of a fast display.
/// </summary>
internal sealed class Snowfall : Control
{
    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<Snowfall, IBrush?>(nameof(Foreground));

    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(33);

    // Flakes per million square pixels: about 90 on a 1280×720 area
    private const double Density = 100;
    private const int MaxFlakes = 400;

    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = new();
    private readonly Random _random = new();
    private Flake[] _flakes = [];
    private IDisposable? _shown;
    private bool _isShown;
    private bool _isWinter;
    private Size _size;

    static Snowfall()
    {
        AffectsRender<Snowfall>(ForegroundProperty);
    }

    public Snowfall()
    {
        IsHitTestVisible = false;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = Interval };
        _timer.Tick += (_, _) => Step();
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        _isWinter = this.TryFindResource("IsWinterKit", out var isWinterKit) && isWinterKit is true;
        Motion.Changed += Update;
        _shown = ShownState.Watch(this, isShown =>
        {
            _isShown = isShown;
            Update();
        });
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        _shown?.Dispose();
        _shown = null;
        Motion.Changed -= Update;
        _isShown = false;
        Update();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);

        _size = e.NewSize;
        Populate();
    }

    public override void Render(DrawingContext context)
    {
        if (!_isWinter || _flakes.Length == 0)
            return;

        var color = (Foreground as ISolidColorBrush)?.Color ?? Colors.White;

        foreach (ref readonly var flake in _flakes.AsSpan())
        {
            var brush = new ImmutableSolidColorBrush(color, flake.Opacity);
            context.DrawEllipse(brush, null, new Point(flake.X, flake.Y), flake.Radius, flake.Radius);
        }
    }

    private void Update()
    {
        IsVisible = _isWinter;

        var isMoving = _isWinter && Motion.IsEnabled && _isShown;
        if (isMoving == _timer.IsEnabled)
            return;

        if (isMoving)
        {
            _clock.Restart();
            _timer.Start();
            return;
        }

        _timer.Stop();
        _clock.Reset();
    }

    // Spreads the flakes over the whole area, so the snow is already falling when it is first seen
    private void Populate()
    {
        if (_size.Width <= 0 || _size.Height <= 0)
        {
            _flakes = [];
            return;
        }

        var count = (int)Math.Min(MaxFlakes, _size.Width * _size.Height / 1_000_000 * Density);
        var flakes = new Flake[count];
        for (var i = 0; i < count; i++)
            flakes[i] = NewFlake(_random.NextDouble() * _size.Height);

        _flakes = flakes;
        InvalidateVisual();
    }

    private Flake NewFlake(double y)
    {
        // Small flakes are the far ones: fainter and slower, which gives the snow some depth
        var depth = _random.NextDouble();
        return new Flake
        {
            X = _random.NextDouble() * _size.Width,
            Y = y,
            Radius = 0.8 + depth * 1.6,
            Opacity = 0.08 + depth * 0.22,
            Speed = 14 + depth * 26,
            Sway = 6 + _random.NextDouble() * 14,
            SwaySpeed = 0.3 + _random.NextDouble() * 0.6,
            Phase = _random.NextDouble() * Math.PI * 2
        };
    }

    private void Step()
    {
        var seconds = Math.Min(_clock.Elapsed.TotalSeconds, 0.1);
        _clock.Restart();

        var flakes = _flakes.AsSpan();
        for (var i = 0; i < flakes.Length; i++)
        {
            ref var flake = ref flakes[i];
            flake.Phase += flake.SwaySpeed * seconds;
            flake.Y += flake.Speed * seconds;
            flake.X += Math.Cos(flake.Phase) * flake.Sway * flake.SwaySpeed * seconds;

            if (flake.Y - flake.Radius > _size.Height)
                flake = NewFlake(-flake.Radius);
            else if (flake.X < -flake.Radius)
                flake.X += _size.Width + flake.Radius * 2;
            else if (flake.X > _size.Width + flake.Radius)
                flake.X -= _size.Width + flake.Radius * 2;
        }

        InvalidateVisual();
    }

    private struct Flake
    {
        public double X;
        public double Y;
        public double Radius;
        public double Opacity;
        public double Speed;
        public double Sway;
        public double SwaySpeed;
        public double Phase;
    }
}
