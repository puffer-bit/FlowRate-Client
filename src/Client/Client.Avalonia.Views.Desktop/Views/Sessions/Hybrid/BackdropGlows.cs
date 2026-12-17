using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Client.Avalonia.Styles.Animation;

namespace Client.Views.Sessions.Hybrid;

/// <summary>
/// Moves the glows of the session backdrop along their closed paths while the backdrop is shown and
/// animations are switched on. A style animation would redraw the whole backdrop on every frame of
/// the display, 144 times a second on a fast one, though a glow moves less than a pixel a frame;
/// the timer moves them 20 times a second, which looks the same.
/// </summary>
internal sealed class BackdropGlows : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(50);

    private readonly Glow[] _glows;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = new();
    private readonly IDisposable _shown;
    private bool _isShown;

    /// <param name="backdrop">Watched by <see cref="ShownState"/>.</param>
    public BackdropGlows(Control backdrop, params Glow[] glows)
    {
        _glows = glows;
        // Not the constructor with a handler: it starts the timer, and Update would then never start the clock
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = Interval };
        _timer.Tick += (_, _) => Move();

        Motion.Changed += Update;
        _shown = ShownState.Watch(backdrop, isShown =>
        {
            _isShown = isShown;
            Update();
        });
    }

    public void Dispose()
    {
        _shown.Dispose();
        Motion.Changed -= Update;
        _timer.Stop();
    }

    private void Update()
    {
        var isMoving = Motion.IsEnabled && _isShown;

        if (isMoving == _timer.IsEnabled)
            return;

        if (isMoving)
        {
            _clock.Start();
            _timer.Start();
            Move();
            return;
        }

        _timer.Stop();
        _clock.Reset();

        foreach (var glow in _glows)
            glow.Rest();
    }

    private void Move()
    {
        var elapsed = _clock.Elapsed.TotalSeconds;

        foreach (var glow in _glows)
            glow.MoveTo(elapsed);
    }

    /// <summary>
    /// A glow, the closed path it wanders along and the slow breath of its size and brightness.
    /// </summary>
    public sealed class Glow
    {
        private readonly Control _target;
        private readonly double _duration;
        private readonly double _breath;
        private readonly (double X, double Y)[] _points;
        private readonly ScaleTransform _scale = new();
        private readonly TranslateTransform _offset = new();

        /// <param name="target">The glow; its render transform is replaced.</param>
        /// <param name="duration">One loop of the path.</param>
        /// <param name="breath">One breath: the glow grows, brightens and comes back.</param>
        /// <param name="points">Offsets the path passes through, in order; it closes back to the first.</param>
        public Glow(Control target, TimeSpan duration, TimeSpan breath, params (double X, double Y)[] points)
        {
            _target = target;
            _duration = duration.TotalSeconds;
            _breath = breath.TotalSeconds;
            _points = points;

            target.RenderTransformOrigin = RelativePoint.Center;
            target.RenderTransform = new TransformGroup { Children = { _scale, _offset } };
        }

        public void MoveTo(double seconds)
        {
            // A closed Catmull-Rom spline: the glow passes every point without a corner and keeps
            // its pace, so neither the turns nor the end of the loop show
            var count = _points.Length;
            var position = seconds % _duration / _duration * count;
            var index = (int)position;
            var t = position - index;

            var p0 = _points[(index - 1 + count) % count];
            var p1 = _points[index % count];
            var p2 = _points[(index + 1) % count];
            var p3 = _points[(index + 2) % count];

            _offset.X = Spline(p0.X, p1.X, p2.X, p3.X, t);
            _offset.Y = Spline(p0.Y, p1.Y, p2.Y, p3.Y, t);

            // From 0 to 1 and back, eased at both ends
            var breath = (1 - Math.Cos(2 * Math.PI * (seconds % _breath) / _breath)) / 2;
            _scale.ScaleX = _scale.ScaleY = 0.92 + 0.16 * breath;
            _target.Opacity = 0.8 + 0.2 * breath;
        }

        public void Rest()
        {
            _offset.X = _offset.Y = 0;
            _scale.ScaleX = _scale.ScaleY = 1;
            _target.Opacity = 1;
        }

        private static double Spline(double p0, double p1, double p2, double p3, double t) =>
            0.5 * (2 * p1 + (p2 - p0) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t * t
                   + (3 * p1 - p0 - 3 * p2 + p3) * t * t * t);
    }
}
