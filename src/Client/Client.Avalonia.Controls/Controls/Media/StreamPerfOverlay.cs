using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
using Client.Analyzers.Streams;
using Client.Avalonia.Controls.Menus;
using Client.Avalonia.Localization;
using Client.Avalonia.Styles.Animation;
using Client.Core.Media;
using Client.Core.Settings;

namespace Client.Avalonia.Controls.Media;

/// <summary>
/// The statistics of one stream drawn over its picture: a line of the main values and the worst trouble; a click
/// opens a card that tells what is wrong, what encodes or decodes, and how the frames, the loss and the delay went
/// over the last half minute; the details below it hold every measurement. Only what this device measured is shown.
/// </summary>
/// <remarks>
/// What is open is kept by each stream, see <see cref="PerfExpansion"/>. A right click, or holding a finger, opens a
/// menu that copies the statistics or collapses them. The lines are made by <see cref="StreamPerfLines"/>.
/// </remarks>
public sealed class StreamPerfOverlay : Control
{
    private const double FontSize = 11;
    private const double SmallFontSize = 10;
    private const double Padding = 8;
    private const double ColumnGap = 10;
    private const double LineGap = 2;
    private const double SectionGap = 6;
    private const double DotSize = 7;
    private const double DotGap = 6;
    private const double ChevronSize = 8;
    private const double BarHeight = 6;
    private const double LegendGap = 10;

    // How much narrower the collapsed line has to get to shrink: more than a digit or two, so it does not twitch
    private const double LineSlack = 24;

    // The card keeps its width whatever the values are
    private const double CardWidth = 340;
    private const double MaxLabelWidth = 140;
    private const double GraphWidth = 78;

    // A gap between two readings the graph does not draw over
    private static readonly TimeSpan GraphGap = TimeSpan.FromSeconds(5);

    // How often the rates are read while no statistics of the media come
    private static readonly TimeSpan IdleInterval = TimeSpan.FromSeconds(1);

    // The stages of the delay, told apart by how dense the colour is
    private static readonly double[] StageOpacities = [1, 0.7, 0.45, 0.25];

    // The dot of a stream nothing is known of yet fades out and back
    private static readonly TimeSpan PulsePeriod = TimeSpan.FromSeconds(1.4);
    private static readonly TimeSpan PulseStep = TimeSpan.FromMilliseconds(50);
    private const double PulseMinOpacity = 0.2;

    // Statistics older than this tell nothing of now
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(6);

    private static readonly FontFeatureCollection TabularDigits = [FontFeature.Parse("tnum")];

    /// <summary>
    /// What of the statistics of one stream is open: as last clicked on them, as the setting says until
    /// then. A stream keeps its own, so that it outlives the views that draw it.
    /// </summary>
    public sealed class PerfExpansion
    {
        private bool _clicked;
        private int? _clickedVersion;

        /// <summary>The details below the card are open.</summary>
        internal bool IsDetailed { get; set; }

        /// <param name="isSmall">A small picture has no room for the card, so it opens there only when asked.</param>
        internal bool IsExpanded(bool isSmall) =>
            _clickedVersion == _settingVersion ? _clicked : _isExpandedSetting && !isSmall;

        internal void Toggle(bool isSmall)
        {
            _clicked = !IsExpanded(isSmall);
            _clickedVersion = _settingVersion;
        }
    }

    public static readonly StyledProperty<bool> IsExpandedTileProperty =
        AvaloniaProperty.Register<StreamPerfOverlay, bool>(nameof(IsExpandedTile));

    public static readonly StyledProperty<bool> IsSmallProperty =
        AvaloniaProperty.Register<StreamPerfOverlay, bool>(nameof(IsSmall));

    // Counts the changes of the setting: a click holds only until the next one
    private static int _settingVersion;
    private static bool _isExpandedSetting = DebugSettings.Current.IsMediaPerfExpanded;
    private static event Action? ExpandedChanged;

    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _pulse;
    private IDisposable? _shownWatch;
    private readonly StreamPerfHistory _history = new();
    private readonly Typeface _typeface = new(FontFamily.Default);
    private readonly Typeface _boldTypeface = new(FontFamily.Default, weight: FontWeight.SemiBold);

    // The lines to lay out, and the ones drawn: swapped in whole by the layout, so a render that comes before it
    // still finds every line ready
    private IReadOnlyList<StreamPerfLine> _lines = [];
    private IReadOnlyList<Row> _rows = [];
    private double _labelWidth;

    // The collapsed line grows with its text at once and shrinks only past LineSlack
    private double _lineWidth;

    private volatile Measured? _measured;
    private TimeSpan _measuredAt;
    private bool _isShown;
    // A hold of a finger asks for the menu: lifting it afterwards is not a tap
    private bool _menuRequested;

    static StreamPerfOverlay()
    {
        AffectsMeasure<StreamPerfOverlay>(IsExpandedTileProperty);
        IsExpandedTileProperty.Changed.AddClassHandler<StreamPerfOverlay>((overlay, _) => overlay.Refresh());
        IsSmallProperty.Changed.AddClassHandler<StreamPerfOverlay>((overlay, _) => overlay.Refresh());

        DebugSettings.Changed += () =>
        {
            // The setting decides again once it changes, whatever was clicked since
            if (DebugSettings.Current.IsMediaPerfExpanded == _isExpandedSetting)
                return;

            _isExpandedSetting = DebugSettings.Current.IsMediaPerfExpanded;
            _settingVersion++;
            Dispatcher.UIThread.Post(() => ExpandedChanged?.Invoke());
        };
    }

    public StreamPerfOverlay()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = IdleInterval };
        _timer.Tick += (_, _) =>
        {
            // The statistics refresh the lines as they come
            if (Now - _measuredAt > DebugSettings.Current.MediaPerfInterval + IdleInterval)
                Refresh();
        };
        // Only redraws, and runs only while something waits
        _pulse = new DispatcherTimer(DispatcherPriority.Background) { Interval = PulseStep };
        _pulse.Tick += (_, _) => InvalidateVisual();
        Cursor = new Cursor(StandardCursorType.Hand);
        IsVisible = false;
        AddHandler(ContextRequestedEvent, OnContextRequested);
        // A tap on the statistics is theirs, not one on the picture under them
        AddHandler(TappedEvent, (_, e) => e.Handled = true);
    }

    /// <summary>Whether the statistics of the screen drawn now are expanded; set before <see cref="Reset"/>.</summary>
    public PerfExpansion Expansion { get; set; } = new();

    /// <summary>The screen fills the view, for <see cref="MediaPerfOverlayMode.ExpandedOnly"/>.</summary>
    public bool IsExpandedTile
    {
        get => GetValue(IsExpandedTileProperty);
        set => SetValue(IsExpandedTileProperty, value);
    }

    /// <summary>The picture is small, so the statistics stay one line until they are clicked.</summary>
    public bool IsSmall
    {
        get => GetValue(IsSmallProperty);
        set => SetValue(IsSmallProperty, value);
    }

    /// <summary>Reads the counters of the frames as they are drawn now, or null while nothing draws them.</summary>
    public Func<FrameStats?>? ReadFrames { get; set; }

    /// <summary>Tells how the frames reach the screen, for the drawing part; null where it is not known.</summary>
    public Func<string?>? ReadRoute { get; set; }

    /// <summary>Reads what is wrong with the stream, as the badges show it.</summary>
    public Func<IReadOnlyList<StreamIssue>>? ReadIssues { get; set; }

    /// <summary>Tells the name of the codec of the stream.</summary>
    public Func<string?>? ReadCodec { get; set; }

    /// <summary>Tells the size of the frames; null before the first one.</summary>
    public Func<(int Width, int Height)?>? ReadPictureSize { get; set; }

    /// <summary>
    /// Takes the latest window of the statistics of the screen; null while there is none, as before
    /// the first one. Any thread.
    /// </summary>
    public void SetPerf(StreamPerf? stream, NetworkPerf? network)
    {
        _measured = new Measured(stream, network);

        if (Dispatcher.UIThread.CheckAccess())
            TakeMeasured();
        else
            Dispatcher.UIThread.Post(TakeMeasured);
    }

    private void TakeMeasured()
    {
        if (_measured is not { } measured)
            return;

        _measuredAt = Now;

        // Kept while the line is hidden or collapsed too: the card opens with its graphs filled
        if (measured.Stream != null && IsWanted)
            _history.Add(Read());

        Refresh();
    }
    /// <summary>Forgets the statistics and the graphs, for another screen.</summary>
    public void Reset()
    {
        _measured = null;
        _history.Clear();
        _lineWidth = 0;
        Refresh();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Strings.LanguageChanged += Refresh;
        ExpandedChanged += Refresh;
        DebugSettings.Changed += OnSettingsChanged;
        // The overlay hides itself while the settings leave it out, so it reads only while it is on and shown
        _shownWatch = ShownState.Watch(this, OnShownChanged);
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Strings.LanguageChanged -= Refresh;
        ExpandedChanged -= Refresh;
        DebugSettings.Changed -= OnSettingsChanged;
        _shownWatch?.Dispose();
        _shownWatch = null;
        _isShown = false;
        _timer.Stop();
        _pulse.Stop();
    }

    private void OnShownChanged(bool isShown)
    {
        _isShown = isShown;

        if (!isShown)
        {
            _timer.Stop();
            _pulse.Stop();
            return;
        }

        _timer.Start();
        Refresh();
    }

    private void OnSettingsChanged() => Dispatcher.UIThread.Post(Refresh);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _menuRequested = false;

        // A finger toggles as it is lifted, as it may be holding for the menu or starting to scroll
        if (e.Pointer.Type != PointerType.Mouse || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        Toggle(e.GetPosition(this));
        e.Handled = true;
    }

    // A double click here is two clicks on the statistics, not one that expands the screen
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (e.Pointer.Type != PointerType.Mouse && !_menuRequested &&
            new Rect(Bounds.Size).Contains(e.GetPosition(this)))
            Toggle(e.GetPosition(this));

        e.Handled = true;
    }

    private void Toggle(Point position)
    {
        if (_rows.Any(row => row.Line.Kind == StreamPerfLineKind.Toggle && position.Y >= row.Top && position.Y < row.Top + row.Height))
            Expansion.IsDetailed = !Expansion.IsDetailed;
        else
            Expansion.Toggle(IsSmall);

        _lineWidth = 0;
        ExpandedChanged?.Invoke();
    }

    private void ToggleExpanded() => Toggle(new Point(-1, -1));

    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        _menuRequested = true;

        var copy = new MenuItemButton
        {
            Content = Strings.Get("hybrid.screen.perf.copy"),
            Icon = this.FindResource("CopyIcon") as IImage
        };
        var toggle = new MenuItemButton
        {
            Content = Strings.Get(Expansion.IsExpanded(IsSmall) ? "hybrid.screen.perf.collapse" : "hybrid.screen.perf.expand"),
            Icon = this.FindResource(Expansion.IsExpanded(IsSmall) ? "CollapseIcon" : "ExpandIcon") as IImage
        };
        var menu = new Flyout
        {
            Content = new StackPanel { Spacing = 2, Children = { copy, new Separator(), toggle } }
        };
        copy.Click += async (_, _) =>
        {
            // Read before the menu closes, so that it is what was on screen at the click
            var text = StreamPerfLines.Report(Read(), _history, DebugSettings.Current);
            menu.Hide();

            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                await clipboard.SetTextAsync(text);
        };
        toggle.Click += (_, _) =>
        {
            menu.Hide();
            ToggleExpanded();
        };
        menu.ShowAt(this, true);
        e.Handled = true;
    }

    private static TimeSpan Now => TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>The settings ask for the statistics of this stream.</summary>
    private bool IsWanted => DebugSettings.Current.MediaPerfOverlay == MediaPerfOverlayMode.AllStreams ||
                             (DebugSettings.Current.MediaPerfOverlay == MediaPerfOverlayMode.ExpandedOnly && IsExpandedTile);

    private StreamPerfReading Read()
    {
        var measured = Now - _measuredAt <= StaleAfter ? _measured : null;

        return new StreamPerfReading(measured?.Stream, measured?.Network, ReadFrames?.Invoke())
        {
            Issues = ReadIssues?.Invoke() ?? [],
            Codec = ReadCodec?.Invoke(),
            Route = ReadRoute?.Invoke(),
            PictureSize = ReadPictureSize?.Invoke()
        };
    }

    private void Refresh()
    {
        IsVisible = IsWanted;

        // Nobody sees it: it is refreshed as it is shown again
        if (!IsVisible || !_isShown)
        {
            _pulse.Stop();
            return;
        }

        _lines = StreamPerfLines.Build(Read(), _history, DebugSettings.Current, Expansion.IsExpanded(IsSmall),
            Expansion.IsDetailed);
        _pulse.IsEnabled = Motion.IsEnabled && _lines.Any(line => line.IsWaiting);
        InvalidateMeasure();
        InvalidateVisual();
    }

    // ---- Layout ----

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_lines.Count == 0)
            return default;

        var isLine = _lines.Count == 1;
        var width = Math.Min(isLine ? double.PositiveInfinity : CardWidth, availableSize.Width);
        var inner = Math.Max(0, width - Padding * 2);

        _labelWidth = isLine
            ? 0
            : _lines.Where(line => line.Kind == StreamPerfLineKind.Pair)
                .Select(line => CreateText(line.Label).Width)
                .DefaultIfEmpty(0)
                .Max();
        _labelWidth = Math.Min(_labelWidth, Math.Min(MaxLabelWidth, inner / 2));

        var rows = new List<Row>(_lines.Count);
        var top = Padding;

        foreach (var line in _lines)
        {
            top += line.Kind switch
            {
                StreamPerfLineKind.Header or StreamPerfLineKind.Toggle => SectionGap,
                StreamPerfLineKind.Delay => LineGap,
                _ => 0
            };

            var row = CreateRow(line, top, inner);
            rows.Add(row);
            top += row.Height + LineGap;
        }

        _rows = rows;

        if (isLine)
        {
            var row = rows[0];
            var needed = Padding * 2 + DotSize + DotGap * 2 + ChevronSize + row.Label!.Width +
                         (row.Value == null ? 0 : DotGap + row.Value.Width);

            if (needed > _lineWidth || _lineWidth - needed > LineSlack)
                _lineWidth = needed;

            width = Math.Min(Math.Ceiling(_lineWidth), availableSize.Width);
        }

        return new Size(width, top - LineGap + Padding);
    }

    private Row CreateRow(StreamPerfLine line, double top, double width)
    {
        switch (line.Kind)
        {
            case StreamPerfLineKind.Pair:
                var label = CreateText(line.Label, width: _labelWidth);
                var value = CreateText(line.Value!,
                    width: width - _labelWidth - ColumnGap - (line.Graph == null ? 0 : GraphWidth + ColumnGap));
                return new Row(line, top, Math.Max(label.Height, value.Height)) { Label = label, Value = value };

            case StreamPerfLineKind.Delay:
                return CreateDelayRow(line, top, width);

            case StreamPerfLineKind.Summary:
                // What does not fit a small picture is cut with an ellipsis, before the chevron
                var room = width - DotSize - DotGap * 2 - ChevronSize;
                var summary = CreateText(line.Label, isBold: true, width: room);
                return new Row(line, top, summary.Height)
                {
                    Label = summary,
                    Value = line.Value == null
                        ? null
                        : CreateText(line.Value, isBold: true, width: Math.Max(1, room - summary.Width - DotGap))
                };

            case StreamPerfLineKind.Status:
                var status = CreateText(line.Label, width: width - DotSize - DotGap, isWrapped: true);
                return new Row(line, top, status.Height) { Label = status };

            default:
                var text = CreateText(line.Label, line.Kind != StreamPerfLineKind.Text, width, isWrapped: true);
                return new Row(line, top, text.Height) { Label = text };
        }
    }

    // The bar and, under it, the name of every stage behind its colour
    private Row CreateDelayRow(StreamPerfLine line, double top, double width)
    {
        var legend = new List<(FormattedText Text, Point Place)>();
        var (x, y) = (0.0, BarHeight + 3);
        var height = 0.0;

        foreach (var (stage, ms) in line.Delay!.Stages)
        {
            var text = CreateText(StreamPerfLines.Describe(stage, ms), size: SmallFontSize);
            var taken = DotSize + 4 + text.Width;

            if (x > 0 && x + taken > width)
            {
                x = 0;
                y += text.Height;
            }

            legend.Add((text, new Point(x, y)));
            x += taken + LegendGap;
            height = y + text.Height;
        }

        return new Row(line, top, height) { Legend = legend };
    }

    private FormattedText CreateText(string text, bool isBold = false, double? width = null, bool isWrapped = false,
        double size = FontSize)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            isBold ? _boldTypeface : _typeface, size, null);
        formatted.SetFontFeatures(TabularDigits);

        if (width is > 0 and < double.PositiveInfinity)
        {
            formatted.MaxTextWidth = width.Value;
            formatted.Trimming = TextTrimming.CharacterEllipsis;

            if (!isWrapped)
                formatted.MaxLineCount = 1;
        }

        return formatted;
    }

    // ---- Drawing ----

    public override void Render(DrawingContext context)
    {
        if (_rows.Count == 0)
            return;

        var background = Brush("BackgroundBrush") is ISolidColorBrush solid
            ? new SolidColorBrush(solid.Color, 0.88)
            : (IBrush)Brushes.Black;
        context.DrawRectangle(background, null, new Rect(Bounds.Size), 6, 6);

        using var clip = context.PushClip(new Rect(Bounds.Size));

        foreach (var row in _rows)
            DrawRow(context, row);
    }

    private void DrawRow(DrawingContext context, Row row)
    {
        var place = new Point(Padding, row.Top);
        var right = Bounds.Width - Padding;

        switch (row.Line.Kind)
        {
            case StreamPerfLineKind.Summary:
                DrawDot(context, row, row.Line.Level);
                place += new Point(DotSize + DotGap, 0);
                DrawText(context, row.Label!, place, StreamPerfLevel.Normal);

                if (row.Value != null)
                    DrawText(context, row.Value, place + new Point(row.Label!.Width + DotGap, 0), row.Line.Level);

                DrawChevron(context, new Point(right - ChevronSize, row.Top + row.Height / 2), _rows.Count > 1);
                break;

            case StreamPerfLineKind.Status:
                DrawDot(context, row, row.Line.Level);
                DrawText(context, row.Label!, place + new Point(DotSize + DotGap, 0), row.Line.Level);
                break;

            case StreamPerfLineKind.Pair:
                DrawText(context, row.Label!, place, StreamPerfLevel.Secondary);
                DrawText(context, row.Value!, place + new Point(_labelWidth + ColumnGap, 0), row.Line.Level);

                if (row.Line.Graph is { } graph)
                    DrawGraph(context, graph, new Rect(right - GraphWidth, row.Top + 1, GraphWidth, row.Height - 2));
                break;

            case StreamPerfLineKind.Delay:
                DrawDelay(context, row, right - Padding);
                break;

            case StreamPerfLineKind.Toggle:
                DrawText(context, row.Label!, place, StreamPerfLevel.Secondary);
                DrawChevron(context, new Point(right - ChevronSize, row.Top + row.Height / 2), Expansion.IsDetailed);
                break;

            default:
                DrawText(context, row.Label!, place, row.Line.Level);
                break;
        }
    }

    private void DrawText(DrawingContext context, FormattedText text, Point place, StreamPerfLevel level)
    {
        text.SetForegroundBrush(BrushOf(level));
        context.DrawText(text, place);
    }

    // At the middle of the first line of the text
    private void DrawDot(DrawingContext context, Row row, StreamPerfLevel level)
    {
        using var opacity = context.PushOpacity(row.Line.IsWaiting && Motion.IsEnabled ? PulseOpacity : 1);
        context.DrawEllipse(BrushOf(level), null,
            new Point(Padding + DotSize / 2, row.Top + Math.Min(row.Height, FontSize * 1.3) / 2), DotSize / 2, DotSize / 2);
    }

    private static double PulseOpacity =>
        PulseMinOpacity + (1 - PulseMinOpacity) * (1 + Math.Cos(Now / PulsePeriod * 2 * Math.PI)) / 2;

    private void DrawChevron(DrawingContext context, Point middle, bool isOpen)
    {
        var pen = new Pen(BrushOf(StreamPerfLevel.Secondary), 1.5, lineCap: PenLineCap.Round);
        var half = ChevronSize / 2;
        var tip = isOpen ? -half / 2 : half / 2;
        var bottom = middle + new Point(half, tip);

        context.DrawLine(pen, middle + new Point(0, -tip), bottom);
        context.DrawLine(pen, bottom, middle + new Point(ChevronSize, -tip));
    }

    private void DrawDelay(DrawingContext context, Row row, double width)
    {
        var delay = row.Line.Delay!;
        var total = delay.TotalMs;
        var accent = Accent;
        var x = Padding;

        for (var index = 0; index < delay.Stages.Count; index++)
        {
            using var opacity = context.PushOpacity(StageOpacities[index % StageOpacities.Length]);
            var part = total > 0 ? delay.Stages[index].Ms / total * width : 0;

            context.FillRectangle(accent, new Rect(x, row.Top, part, BarHeight));
            x += part;

            var (text, place) = row.Legend[index];
            context.FillRectangle(accent,
                new Rect(Padding + place.X, row.Top + place.Y + (text.Height - DotSize) / 2, DotSize, DotSize), 2);
        }

        foreach (var (text, place) in row.Legend)
            DrawText(context, text, new Point(Padding + place.X + DotSize + 4, row.Top + place.Y), StreamPerfLevel.Secondary);
    }

    // Placed by time: the right edge is the latest reading, the left one half a minute before it
    private void DrawGraph(DrawingContext context, StreamPerfGraph graph, Rect area)
    {
        double Height(double value) => area.Bottom - Math.Min(1, value / graph.Top) * area.Height;

        context.DrawLine(new Pen(BrushOf(StreamPerfLevel.Secondary), 0.5), area.BottomLeft, area.BottomRight);

        if (graph.Warning is { } warning)
            context.DrawLine(new Pen(BrushOf(StreamPerfLevel.Warning), 0.5) { DashStyle = DashStyle.Dash },
                new Point(area.Left, Height(warning)), new Point(area.Right, Height(warning)));

        var last = graph.Points[^1].At;
        var pen = new Pen(Accent, 1.2);
        (TimeSpan At, Point Point)? previous = null;

        foreach (var (at, value) in graph.Points)
        {
            if (value is not { } known)
            {
                previous = null;
                continue;
            }

            var point = new Point(area.Right - (last - at) / StreamPerfHistory.Span * area.Width, Height(known));

            if (previous is { } from && at - from.At <= GraphGap)
                context.DrawLine(pen, from.Point, point);

            previous = (at, point);
        }
    }

    private IBrush? Brush(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) ? value as IBrush : null;

    private IBrush Accent => Brush("LinkTextBrush") ?? BrushOf(StreamPerfLevel.Normal);

    private IBrush BrushOf(StreamPerfLevel level) => level switch
    {
        StreamPerfLevel.Bad => Brush("ErrorBrush"),
        StreamPerfLevel.Warning => Brush("WarningBrush"),
        StreamPerfLevel.Good => Brush("SuccessBrush"),
        StreamPerfLevel.Secondary => Brush("SecondaryTextBrush"),
        _ => Brush("PrimaryTextBrush")
    } ?? Brushes.White;

    private sealed record Measured(StreamPerf? Stream, NetworkPerf? Network);

    /// <summary>A line laid out: its texts and its place from the top.</summary>
    private sealed record Row(StreamPerfLine Line, double Top, double Height)
    {
        public FormattedText? Label { get; init; }
        public FormattedText? Value { get; init; }
        public IReadOnlyList<(FormattedText Text, Point Place)> Legend { get; init; } = [];
    }
}
