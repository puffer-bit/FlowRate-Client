using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Client.Analyzers.Streams;
using Client.Avalonia.Localization;
using Path = Avalonia.Controls.Shapes.Path;

namespace Client.Avalonia.Controls.Media;

/// <summary>
/// Badges over a stream, one per area with trouble: an icon and a couple of words, or the icon alone on a small
/// picture. A click or a tap tells what happened, for how long and what can be done. The worst areas get a badge;
/// the rest are behind a last one that counts them. A badge comes quickly when its area gets an issue, and fades
/// out slowly once the issues there are gone.
/// </summary>
public sealed class StreamIssuesOverlay : StackPanel
{
    public static readonly StyledProperty<IReadOnlyList<StreamIssue>?> IssuesProperty =
        AvaloniaProperty.Register<StreamIssuesOverlay, IReadOnlyList<StreamIssue>?>(nameof(Issues));

    public static readonly StyledProperty<bool> IsCompactProperty =
        AvaloniaProperty.Register<StreamIssuesOverlay, bool>(nameof(IsCompact));

    /// <summary>A picture narrower than this has no room for the words.</summary>
    public const double CompactWidth = 460;

    private const int MaxBadges = 2;
    private const int MaxCompactBadges = 3;

    private static readonly TimeSpan FadeInDuration = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan FadeOutDuration = TimeSpan.FromMilliseconds(2500);

    // Drawn in a 24 × 24 box with a stroke of 2
    private static readonly Geometry NetworkIcon = Geometry.Parse(
        "M4,20 L4,16 M9,20 L9,12 M14,20 L14,8 M19,20 L19,4");
    private static readonly Geometry SourceIcon = Geometry.Parse(
        "M3,5 L21,5 L21,16 L3,16 Z M8,20 L16,20 M12,16 L12,20 M4,2 L20,19");
    private static readonly Geometry AudioIcon = Geometry.Parse(
        "M3,9 L7,9 L12,5 L12,19 L7,15 L3,15 Z M16,9.5 L21,14.5 M21,9.5 L16,14.5");
    private static readonly Geometry CoderIcon = Geometry.Parse(
        "M6,6 L18,6 L18,18 L6,18 Z M10,10 L14,10 L14,14 L10,14 Z M9,6 L9,2 M15,6 L15,2 M9,22 L9,18 M15,22 L15,18 " +
        "M2,9 L6,9 M2,15 L6,15 M18,9 L22,9 M18,15 L22,15");
    private static readonly Geometry RenderIcon = Geometry.Parse(
        "M5.6,19.4 A9,9 0 1 1 18.4,19.4 M12,4 L12,6 M3,13 L5,13 M21,13 L19,13 " +
        "M13.1,11.9 L16.5,8.5 M13.5,13 A1.5,1.5 0 1 1 10.5,13 A1.5,1.5 0 1 1 13.5,13");

    // In the order of the areas, so a badge does not jump when another one comes or goes
    private readonly Dictionary<StreamIssueArea, Badge> _badges = [];
    private readonly Badge _rest = new(null);

    public StreamIssuesOverlay()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 6;

        foreach (var area in Enum.GetValues<StreamIssueArea>())
            Children.Add(_badges[area] = new Badge(area));

        Children.Add(_rest);
    }

    /// <summary>What is wrong now, as the analyzer of the stream tells.</summary>
    public IReadOnlyList<StreamIssue>? Issues
    {
        get => GetValue(IssuesProperty);
        set => SetValue(IssuesProperty, value);
    }

    /// <summary>The picture is small: the badges are icons without words.</summary>
    public bool IsCompact
    {
        get => GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IssuesProperty || change.Property == IsCompactProperty)
            Apply();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Strings.LanguageChanged += Apply;
        Apply();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Strings.LanguageChanged -= Apply;
    }

    private void Apply()
    {
        var areas = (Issues ?? [])
            .GroupBy(issue => issue.Area)
            .OrderByDescending(area => area.Max(issue => issue.Severity))
            .ThenBy(area => area.Key)
            .ToList();
        var limit = IsCompact ? MaxCompactBadges : MaxBadges;
        var shown = areas.Take(limit).ToDictionary(area => area.Key, area => area.ToList());
        var rest = areas.Skip(limit).SelectMany(area => area).ToList();

        foreach (var (area, badge) in _badges)
        {
            if (shown.TryGetValue(area, out var issues))
                badge.Show(issues, StreamIssueTexts.Short(StreamIssue.Worst(issues)!), IsCompact);
            else
                // One that gave its place up still has its trouble, which the last badge tells
                badge.Hide(isAtOnce: rest.Any(issue => issue.Area == area));
        }

        if (rest.Count > 0)
            _rest.Show(rest, $"+{areas.Count - limit}", isCompact: false);
        else
            _rest.Hide(isAtOnce: true);
    }

    private static DynamicResourceExtension BrushOf(StreamIssueSeverity severity) =>
        new(severity == StreamIssueSeverity.Critical ? "ErrorBrush" : "WarningBrush");

    /// <summary>Without a theme of its own class it takes no style of the buttons, only the template below.</summary>
    private sealed class Badge : Button
    {
        private readonly StreamIssueArea? _area;
        private readonly Path? _icon;
        private readonly TextBlock _caption = new()
        {
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        private readonly Border _frame = new() { CornerRadius = new CornerRadius(8), Opacity = 0.9 };
        private readonly StackPanel _details = new() { Spacing = 12, Margin = new Thickness(8, 6), MaxWidth = 300 };
        private readonly DoubleTransition _fade = new() { Property = OpacityProperty };

        private IReadOnlyList<StreamIssue> _issues = [];

        // Counts the shows and hides, so a hide finishing late leaves a badge shown again alone
        private int _version;
        private bool _isLeaving;

        /// <param name="area">Null for the badge of the areas that got none of their own.</param>
        public Badge(StreamIssueArea? area)
        {
            _area = area;
            Height = 32;
            MinWidth = 32;
            Cursor = new Cursor(StandardCursorType.Hand);
            Opacity = 0;
            IsVisible = false;
            Transitions = [_fade];

            _frame[!Border.BackgroundProperty] = new DynamicResourceExtension("BackgroundBrush");
            _caption[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("PrimaryTextBrush");

            var content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Margin = new Thickness(8, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            };

            if (area != null)
            {
                _icon = new Path
                {
                    Data = area switch
                    {
                        StreamIssueArea.Network => NetworkIcon,
                        StreamIssueArea.Source => SourceIcon,
                        StreamIssueArea.Audio => AudioIcon,
                        StreamIssueArea.Encoder or StreamIssueArea.Decoder => CoderIcon,
                        _ => RenderIcon
                    },
                    StrokeThickness = area == StreamIssueArea.Network ? 3 : 2,
                    StrokeLineCap = PenLineCap.Round,
                    StrokeJoin = PenLineJoin.Round,
                    Width = 24,
                    Height = 24
                };
                content.Children.Add(new Viewbox
                {
                    Width = 16,
                    Height = 16,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new Canvas { Width = 24, Height = 24, Children = { _icon } }
                });
            }

            content.Children.Add(_caption);
            Content = content;
            Template = new FuncControlTemplate<Badge>((badge, _) => new Panel
            {
                Background = Brushes.Transparent,
                Children = { badge._frame, new ContentPresenter { Content = badge.Content } }
            });

            // A tap on a badge is not one on the picture, which would open or expand it
            AddHandler(TappedEvent, (_, e) => e.Handled = true);
            AddHandler(DoubleTappedEvent, (_, e) => e.Handled = true);

            var flyout = new Flyout { Content = _details, Placement = PlacementMode.TopEdgeAlignedRight, VerticalOffset = -6 };
            flyout.Opening += (_, _) => FillDetails();
            Flyout = flyout;
        }

        public void Show(IReadOnlyList<StreamIssue> issues, string caption, bool isCompact)
        {
            _version++;
            _isLeaving = false;
            _issues = issues;

            var severity = issues.Max(issue => issue.Severity);
            _caption.Text = caption;
            _caption.IsVisible = !isCompact;

            if (_icon != null)
                _icon[!Shape.StrokeProperty] = BrushOf(severity);

            // Told by more than the colour: a critical badge has a frame
            _frame[!Border.BorderBrushProperty] = BrushOf(severity);
            _frame.BorderThickness = new Thickness(severity == StreamIssueSeverity.Critical ? 2 : 0);

            AutomationProperties.SetName(this, string.Join(". ", issues.Select(StreamIssueTexts.Describe)));
            ToolTip.SetTip(this, isCompact ? caption : null);

            if (Flyout?.IsOpen == true)
                FillDetails();

            _fade.Duration = FadeInDuration;
            _fade.Easing = new QuadraticEaseOut();
            IsVisible = true;
            Opacity = 1;
        }

        public void Hide(bool isAtOnce)
        {
            if (!IsVisible || _isLeaving && !isAtOnce)
                return;

            var version = ++_version;

            if (isAtOnce)
            {
                _isLeaving = false;
                IsVisible = false;
                Opacity = 0;
                return;
            }

            _isLeaving = true;
            _fade.Duration = FadeOutDuration;
            _fade.Easing = new SineEaseInOut();
            Opacity = 0;

            // Takes the faded badge out of the row once it is no longer seen
            DispatcherTimer.RunOnce(() =>
            {
                if (version != _version)
                    return;

                _isLeaving = false;
                IsVisible = false;
            }, FadeOutDuration);
        }

        private void FillDetails()
        {
            _details.Children.Clear();
            _details.Children.Add(new TextBlock
            {
                Text = _area is { } area ? StreamIssueTexts.Area(area) : Strings.Get("hybrid.screen.issues.other"),
                FontWeight = FontWeight.SemiBold
            });

            foreach (var issue in _issues.OrderByDescending(issue => issue.Severity))
                _details.Children.Add(CreateDetails(issue));
        }

        private static StackPanel CreateDetails(StreamIssue issue)
        {
            var title = new TextBlock
            {
                Text = StreamIssueTexts.Describe(issue),
                TextWrapping = TextWrapping.Wrap,
                [!TextBlock.ForegroundProperty] = BrushOf(issue.Severity)
            };
            var details = new StackPanel { Spacing = 3, Children = { title } };

            if (StreamIssueTexts.Lasts(issue) is { } lasts)
                details.Children.Add(new TextBlock
                {
                    Text = lasts,
                    FontSize = 12,
                    [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("SecondaryTextBrush")
                });

            details.Children.Add(new TextBlock
            {
                Text = StreamIssueTexts.Advice(issue.Kind),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            });

            return details;
        }
    }
}
