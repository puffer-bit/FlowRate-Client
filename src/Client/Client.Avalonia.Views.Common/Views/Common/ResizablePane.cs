using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Metadata;
using Avalonia.VisualTree;
using Client.Application.Ports.Repositories;
using Client.Avalonia.Styles.Animation;

namespace Client.Views.Shared.Common;

/// <summary>The edge of a <see cref="ResizablePane"/> that holds its grip.</summary>
public enum PaneGripEdge
{
    Left,
    Right
}

/// <summary>
/// A pane beside the main content that the user widens by dragging the grip on one of its edges:
/// the session list on the left of the window, the members and pins of a chat and the peers of a
/// hybrid session on the right. It slides open and shut, a double click on the grip gives it its
/// default width back, and each kind of pane, by its <see cref="PanelKey"/>, keeps its width between runs.
/// </summary>
public sealed class ResizablePane : Control
{
    public static readonly StyledProperty<object?> ContentProperty =
        AvaloniaProperty.Register<ResizablePane, object?>(nameof(Content));
    public static readonly StyledProperty<bool> IsOpenProperty =
        AvaloniaProperty.Register<ResizablePane, bool>(nameof(IsOpen));
    public static readonly StyledProperty<bool> AnimatesOpeningProperty =
        AvaloniaProperty.Register<ResizablePane, bool>(nameof(AnimatesOpening), true);
    public static readonly StyledProperty<string?> PanelKeyProperty =
        AvaloniaProperty.Register<ResizablePane, string?>(nameof(PanelKey));
    public static readonly StyledProperty<PaneGripEdge> GripEdgeProperty =
        AvaloniaProperty.Register<ResizablePane, PaneGripEdge>(nameof(GripEdge));
    public static readonly StyledProperty<double> MinPaneWidthProperty =
        AvaloniaProperty.Register<ResizablePane, double>(nameof(MinPaneWidth), 220);
    public static readonly StyledProperty<double> MaxPaneWidthProperty =
        AvaloniaProperty.Register<ResizablePane, double>(nameof(MaxPaneWidth), 480);
    public static readonly StyledProperty<double> DefaultPaneWidthProperty =
        AvaloniaProperty.Register<ResizablePane, double>(nameof(DefaultPaneWidth), 260);
    public static readonly StyledProperty<double> ContentMinWidthProperty =
        AvaloniaProperty.Register<ResizablePane, double>(nameof(ContentMinWidth), 320);

    // The widths of the kinds of panes, loaded once from the storage
    private static readonly Dictionary<string, double> Widths = new();
    private static readonly Dictionary<string, Task> Loads = new();

    private readonly ContentControl _presenter;
    private readonly Panel _grip;
    private readonly Border _gripLine;
    private readonly Border _gripGlow;

    private double? _resizeStartX;
    private double _resizeStartWidth;

    [Content]
    public object? Content { get => GetValue(ContentProperty); set => SetValue(ContentProperty, value); }

    public bool IsOpen { get => GetValue(IsOpenProperty); set => SetValue(IsOpenProperty, value); }

    /// <summary>Whether opening and shutting slides; off, the pane shows and hides at once.</summary>
    public bool AnimatesOpening { get => GetValue(AnimatesOpeningProperty); set => SetValue(AnimatesOpeningProperty, value); }

    /// <summary>The kind of pane, e.g. "chat" or "hybrid": the panes of a kind share their width.</summary>
    public string? PanelKey { get => GetValue(PanelKeyProperty); set => SetValue(PanelKeyProperty, value); }

    /// <summary>The edge with the grip: the one that faces the main content.</summary>
    public PaneGripEdge GripEdge { get => GetValue(GripEdgeProperty); set => SetValue(GripEdgeProperty, value); }

    public double MinPaneWidth { get => GetValue(MinPaneWidthProperty); set => SetValue(MinPaneWidthProperty, value); }

    public double MaxPaneWidth { get => GetValue(MaxPaneWidthProperty); set => SetValue(MaxPaneWidthProperty, value); }

    public double DefaultPaneWidth { get => GetValue(DefaultPaneWidthProperty); set => SetValue(DefaultPaneWidthProperty, value); }

    /// <summary>What the content beside the pane keeps at least, however far the pane is widened.</summary>
    public double ContentMinWidth { get => GetValue(ContentMinWidthProperty); set => SetValue(ContentMinWidthProperty, value); }

    private double PaneWidth => Math.Clamp(
        PanelKey is { } key && Widths.TryGetValue(key, out var width) ? width : DefaultPaneWidth,
        MinPaneWidth, Math.Max(MinPaneWidth, MaxPaneWidth));

    public ResizablePane()
    {
        ClipToBounds = true;
        Width = 0;
        IsHitTestVisible = false;

        _presenter = new ContentControl { Width = DefaultPaneWidth };

        // A faint line that fades at its ends marks the edge; under the pointer and while dragged
        // a glow in the accent lights up over it
        _gripLine = new Border { Width = 1, IsHitTestVisible = false };
        _gripLine.Bind(Border.BackgroundProperty, this.GetResourceObservable("DividerFadeVerticalBrush"));

        _gripGlow = new Border
        {
            Width = 3,
            CornerRadius = new CornerRadius(1.5),
            Opacity = 0,
            IsHitTestVisible = false,
            Transitions = new Transitions
            {
                new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromSeconds(0.15) }
            }
        };

        // The pointer finds the grip over a wider strip than the line
        _grip = new Panel
        {
            Width = 8,
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.SizeWestEast),
            Children = { _gripLine, _gripGlow }
        };
        _grip.PointerEntered += (_, _) => UpdateGrip();
        _grip.PointerExited += (_, _) => UpdateGrip();
        _grip.PointerPressed += OnGripPressed;
        _grip.PointerMoved += OnGripMoved;
        _grip.PointerReleased += OnGripReleased;
        _grip.PointerCaptureLost += (_, _) => EndResize();
        _grip.DoubleTapped += OnGripDoubleTapped;

        ApplyEdge();
        UpdateGrip();

        var root = new Panel { Children = { _presenter, _grip } };
        LogicalChildren.Add(root);
        VisualChildren.Add(root);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ContentProperty)
            _presenter.Content = change.NewValue;
        else if (change.Property == IsOpenProperty)
            ApplyOpen(animate: AnimatesOpening && this.IsAttachedToVisualTree());
        else if (change.Property == PanelKeyProperty && change.NewValue is string key)
            _ = LoadWidthAsync(key);
        else if (change.Property == GripEdgeProperty)
            ApplyEdge();
        else if (change.Property == DefaultPaneWidthProperty || change.Property == MinPaneWidthProperty
                 || change.Property == MaxPaneWidthProperty)
            ApplyOpen(animate: false);
    }

    // The content is laid out at its full width from the edge that faces away from the grip,
    // so it is uncovered as the pane widens
    private void ApplyEdge()
    {
        var gripOnLeft = GripEdge == PaneGripEdge.Left;
        _presenter.HorizontalAlignment = gripOnLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        _grip.HorizontalAlignment = gripOnLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        _gripLine.HorizontalAlignment = _grip.HorizontalAlignment;
        _gripGlow.HorizontalAlignment = _grip.HorizontalAlignment;
    }

    private void ApplyOpen(bool animate)
    {
        Transitions = animate ? CreateTransitions() : null;
        _presenter.Width = PaneWidth;
        Width = IsOpen ? PaneWidth : 0;
        IsHitTestVisible = IsOpen;
    }

    // Read once for a kind of pane; the panes that come later find it in memory
    private async Task LoadWidthAsync(string key)
    {
        if (!Loads.TryGetValue(key, out var load))
            Loads[key] = load = ReadWidthAsync(key);

        await load;
        if (PanelKey == key && _resizeStartX == null)
            ApplyOpen(animate: false);
    }

    private static async Task ReadWidthAsync(string key)
    {
        try
        {
            if (ViewServices.Get<IPanelWidthsRepository>() is { } widths
                && await widths.GetAsync(key) is { } width)
                Widths.TryAdd(key, width);
        }
        catch (Exception)
        {
            // The width is a convenience: without the storage the pane opens at the default one
        }
    }

    private static async Task SaveWidthAsync(string key, double width)
    {
        try
        {
            if (ViewServices.Get<IPanelWidthsRepository>() is { } widths)
                await widths.SetAsync(key, width);
        }
        catch (Exception)
        {
            // Kept for this run in memory all the same
        }
    }

    private static Transitions CreateTransitions() => new()
    {
        new DoubleTransition
        {
            Property = WidthProperty,
            Duration = Motion.Get(MotionDuration.Short),
            Easing = Motion.Ease(MotionEase.Standard)
        }
    };

    private void UpdateGrip()
    {
        var dragged = _resizeStartX != null;
        _gripGlow.Opacity = _grip.IsPointerOver || dragged ? 1 : 0;
        _gripGlow.Bind(Border.BackgroundProperty,
            this.GetResourceObservable(dragged ? "PaneSplitterPressedBrush" : "PaneSplitterHoverBrush"));
    }

    private void OnGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!IsOpen || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        // The edge follows the pointer, without the easing of opening
        Transitions = null;
        _resizeStartX = e.GetPosition(Parent as Visual ?? this).X;
        _resizeStartWidth = Width;
        e.Pointer.Capture(_grip);
        UpdateGrip();
        e.Handled = true;
    }

    private void OnGripMoved(object? sender, PointerEventArgs e)
    {
        if (_resizeStartX is not { } startX)
            return;

        var room = (Parent as Control)?.Bounds.Width ?? double.PositiveInfinity;
        var maxWidth = Math.Max(MinPaneWidth, Math.Min(MaxPaneWidth, room - ContentMinWidth));
        var shift = e.GetPosition(Parent as Visual ?? this).X - startX;

        // A grip on the left widens the pane as it goes left, one on the right as it goes right
        var width = Math.Clamp(GripEdge == PaneGripEdge.Left ? _resizeStartWidth - shift : _resizeStartWidth + shift,
            MinPaneWidth, maxWidth);

        Width = width;
        _presenter.Width = width;
        e.Handled = true;
    }

    private void OnGripReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_resizeStartX == null)
            return;

        e.Pointer.Capture(null);
        EndResize();
        e.Handled = true;
    }

    private void OnGripDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (!IsOpen)
            return;

        StoreWidth(DefaultPaneWidth);
        ApplyOpen(animate: AnimatesOpening);
        e.Handled = true;
    }

    private void EndResize()
    {
        if (_resizeStartX == null)
            return;

        _resizeStartX = null;
        StoreWidth(Width);
        if (AnimatesOpening)
            Transitions = CreateTransitions();
        UpdateGrip();
    }

    private void StoreWidth(double width)
    {
        if (PanelKey is not { } key)
            return;

        Widths[key] = width;
        _ = SaveWidthAsync(key, width);
    }
}
