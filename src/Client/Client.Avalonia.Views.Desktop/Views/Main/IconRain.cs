using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;

namespace Client.Views.Main;

/// <summary>
/// A waterfall of random icons of the application over the whole background.
/// </summary>
internal sealed class IconRain : Control
{
    private const double AreaPerDrop = 9000;

    private readonly List<IImage> _icons = [];
    private readonly List<Drop> _drops = [];
    private TimeSpan? _lastFrame;
    private bool _isRunning;
    private bool _isPouring;
    private int _run;

    /// <summary>
    /// Starts new icons falling, or stops them; those already on the way fall to the end.
    /// </summary>
    public void Toggle()
    {
        if (_isPouring)
        {
            _isPouring = false;
            // Those still above the screen have not been seen: they are not to come
            _drops.RemoveAll(drop => drop.Y + drop.Size <= 0);
            return;
        }

        if (_icons.Count == 0)
            CollectIcons();
        if (_icons.Count == 0 || TopLevel.GetTopLevel(this) is null || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        // They all start above the screen, so the waterfall pours in
        var count = (int)(Bounds.Width * Bounds.Height / AreaPerDrop);
        for (var i = 0; i < count; i++)
            _drops.Add(NewDrop(-Random.Shared.NextDouble() * Bounds.Height));

        _isPouring = true;
        if (_isRunning)
            return;

        _isRunning = true;
        RequestFrame(++_run);
    }

    private void Stop()
    {
        _isRunning = false;
        _isPouring = false;
        _lastFrame = null;
        _drops.Clear();
        InvalidateVisual();
    }

    private void RequestFrame(int run) => TopLevel.GetTopLevel(this)?.RequestAnimationFrame(time => OnFrame(time, run));

    private void OnFrame(TimeSpan time, int run)
    {
        // A frame asked for before a stop must not drive the next waterfall too
        if (!_isRunning || run != _run)
            return;

        if (!IsEffectivelyVisible)
        {
            Stop();
            return;
        }

        var seconds = _lastFrame is { } last ? Math.Min((time - last).TotalSeconds, 0.05) : 0;
        _lastFrame = time;

        // From the end, as the ones that fell out are removed
        for (var i = _drops.Count - 1; i >= 0; i--)
        {
            var drop = _drops[i];
            drop.Y += drop.Speed * seconds;
            if (drop.Y <= Bounds.Height)
                _drops[i] = drop;
            else if (_isPouring)
                _drops[i] = NewDrop(-drop.Size);
            else
                _drops.RemoveAt(i);
        }

        if (_drops.Count == 0)
        {
            Stop();
            return;
        }

        InvalidateVisual();
        RequestFrame(run);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_isRunning)
            Stop();
    }

    public override void Render(DrawingContext context)
    {
        foreach (var drop in _drops)
        {
            var size = drop.Icon.Size;
            if (size.Width <= 0 || size.Height <= 0)
                continue;

            // The whole icon with its own proportions, in a square of the size of the drop
            var scale = drop.Size / Math.Max(size.Width, size.Height);

            // Moved by a transform and drawn at the origin: a drawing scaled into a rectangle elsewhere
            // has its position scaled too, and the rectangle cuts a part of it off
            using (context.PushTransform(Matrix.CreateTranslation(drop.X, drop.Y)))
            using (context.PushOpacity(drop.Opacity))
                context.DrawImage(drop.Icon, new Rect(0, 0, size.Width * scale, size.Height * scale));
        }
    }

    private Drop NewDrop(double y)
    {
        var size = 16 + Random.Shared.NextDouble() * 24;
        // The bigger ones are nearer: faster and brighter
        var depth = (size - 16) / 24;
        return new Drop
        {
            Icon = _icons[Random.Shared.Next(_icons.Count)],
            X = Random.Shared.NextDouble() * Math.Max(0, Bounds.Width - size),
            Y = y,
            Size = size,
            Speed = 120 + depth * 260 + Random.Shared.NextDouble() * 60,
            Opacity = 0.25 + depth * 0.45
        };
    }

    private void CollectIcons()
    {
        if (global::Avalonia.Application.Current is { } application)
            Collect(application.Resources);

        void Collect(IResourceProvider provider)
        {
            if (provider is ResourceInclude include)
            {
                Collect(include.Loaded);
                return;
            }

            if (provider is not IResourceDictionary dictionary)
                return;

            foreach (var key in dictionary.Keys)
            {
                if (key is string name && name.EndsWith("Icon", StringComparison.Ordinal)
                    && this.TryFindResource(name, ActualThemeVariant, out var value) && value is IImage icon)
                    _icons.Add(icon);
            }

            foreach (var merged in dictionary.MergedDictionaries)
                Collect(merged);
        }
    }

    private struct Drop
    {
        public IImage Icon;
        public double X;
        public double Y;
        public double Size;
        public double Speed;
        public double Opacity;
    }
}
