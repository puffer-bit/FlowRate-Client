using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Rendering;

namespace Client.Avalonia.Controls.Chat;

/// <summary>
/// The time of a message, its receipt and the mark of a message on its way, drawn by one control. A message row
/// shows them in several places (after the last word of a bubble, on its pictures, on a line of their own, in the
/// status column of the list), and built from text blocks, view boxes and paths every place cost a row about
/// fifteen controls. Laid out from left to right: the time, one or two checks (or the icons
/// <see cref="SentIcon"/> and <see cref="ReadIcon"/> when given), then a clock while the message goes or a red
/// mark once it did not; the parts that are off take no room. A click on the red mark raises
/// <see cref="SendStatusClickEvent"/>. Its styles are in ChatMessageMetaStyle (Views.Common).
/// </summary>
public sealed class ChatMessageMeta : Control, ICustomHitTest
{
    public static readonly RoutedEvent<RoutedEventArgs> SendStatusClickEvent =
        RoutedEvent.Register<ChatMessageMeta, RoutedEventArgs>(nameof(SendStatusClick), RoutingStrategies.Bubble);

    public static readonly StyledProperty<string?> TimeProperty =
        AvaloniaProperty.Register<ChatMessageMeta, string?>(nameof(Time));

    public static readonly StyledProperty<bool> IsDeliveredProperty =
        AvaloniaProperty.Register<ChatMessageMeta, bool>(nameof(IsDelivered));

    public static readonly StyledProperty<bool> IsReadProperty =
        AvaloniaProperty.Register<ChatMessageMeta, bool>(nameof(IsRead));

    public static readonly StyledProperty<bool> IsSendingProperty =
        AvaloniaProperty.Register<ChatMessageMeta, bool>(nameof(IsSending));

    public static readonly StyledProperty<bool> IsSendFailedProperty =
        AvaloniaProperty.Register<ChatMessageMeta, bool>(nameof(IsSendFailed));

    /// <summary>Drawn for a delivered message instead of one check.</summary>
    public static readonly StyledProperty<IImage?> SentIconProperty =
        AvaloniaProperty.Register<ChatMessageMeta, IImage?>(nameof(SentIcon));

    /// <summary>Drawn for a read message instead of two checks.</summary>
    public static readonly StyledProperty<IImage?> ReadIconProperty =
        AvaloniaProperty.Register<ChatMessageMeta, IImage?>(nameof(ReadIcon));

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<ChatMessageMeta>();

    public static readonly StyledProperty<double> FontSizeProperty =
        TextElement.FontSizeProperty.AddOwner<ChatMessageMeta>();

    public static readonly StyledProperty<FontFamily> FontFamilyProperty =
        TextElement.FontFamilyProperty.AddOwner<ChatMessageMeta>();

    /// <summary>The checks of a read message; the foreground when not set.</summary>
    public static readonly StyledProperty<IBrush?> ReadBrushProperty =
        AvaloniaProperty.Register<ChatMessageMeta, IBrush?>(nameof(ReadBrush));

    /// <summary>The plate of the red mark of a message that did not go.</summary>
    public static readonly StyledProperty<IBrush?> FailedBrushProperty =
        AvaloniaProperty.Register<ChatMessageMeta, IBrush?>(nameof(FailedBrush), Brushes.IndianRed);

    public static readonly StyledProperty<double> ReceiptSizeProperty =
        AvaloniaProperty.Register<ChatMessageMeta, double>(nameof(ReceiptSize), 15);

    public static readonly StyledProperty<double> StatusSizeProperty =
        AvaloniaProperty.Register<ChatMessageMeta, double>(nameof(StatusSize), 14);

    /// <summary>Room around the parts, taken only while there is a part to show.</summary>
    public static readonly StyledProperty<Thickness> PaddingProperty =
        AvaloniaProperty.Register<ChatMessageMeta, Thickness>(nameof(Padding));

    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<ChatMessageMeta, double>(nameof(Spacing), 3);

    // The marks are drawn in a box of 24 by 24, as the icons they replace
    private const double GlyphBox = 24;
    private static readonly Geometry OneCheck = Geometry.Parse("M5 12.5 L9.5 17 L19 7.5");
    private static readonly Geometry TwoChecks = Geometry.Parse("M1.5 12.5 L6 17 L15.5 7.5 M10.5 15.5 L12 17 L21.5 7.5");
    private static readonly Geometry Clock = Geometry.Parse("M12,3 A9,9 0 1 1 11.99,3 Z M12,7 V12 L15,14");
    private static readonly Geometry Exclamation = Geometry.Parse("M12,6.5 V13.5 M12,17.4 V17.5");
    private static readonly IPen ExclamationPen = new ImmutablePen(Brushes.White, 2.8, lineCap: PenLineCap.Round);

    private FormattedText? _text;
    // Where the parts lie after the last arrange, in the control's own coordinates
    private Rect _timeRect, _receiptRect, _statusRect;

    static ChatMessageMeta()
    {
        AffectsMeasure<ChatMessageMeta>(TimeProperty, IsDeliveredProperty, IsReadProperty, IsSendingProperty,
            IsSendFailedProperty, SentIconProperty, ReadIconProperty, FontSizeProperty, FontFamilyProperty,
            ReceiptSizeProperty, StatusSizeProperty, SpacingProperty, PaddingProperty);
        AffectsRender<ChatMessageMeta>(ForegroundProperty, ReadBrushProperty, FailedBrushProperty);
    }

    public string? Time { get => GetValue(TimeProperty); set => SetValue(TimeProperty, value); }
    public bool IsDelivered { get => GetValue(IsDeliveredProperty); set => SetValue(IsDeliveredProperty, value); }
    public bool IsRead { get => GetValue(IsReadProperty); set => SetValue(IsReadProperty, value); }
    public bool IsSending { get => GetValue(IsSendingProperty); set => SetValue(IsSendingProperty, value); }
    public bool IsSendFailed { get => GetValue(IsSendFailedProperty); set => SetValue(IsSendFailedProperty, value); }
    public IImage? SentIcon { get => GetValue(SentIconProperty); set => SetValue(SentIconProperty, value); }
    public IImage? ReadIcon { get => GetValue(ReadIconProperty); set => SetValue(ReadIconProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public double FontSize { get => GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public FontFamily FontFamily { get => GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }
    public IBrush? ReadBrush { get => GetValue(ReadBrushProperty); set => SetValue(ReadBrushProperty, value); }
    public IBrush? FailedBrush { get => GetValue(FailedBrushProperty); set => SetValue(FailedBrushProperty, value); }
    public double ReceiptSize { get => GetValue(ReceiptSizeProperty); set => SetValue(ReceiptSizeProperty, value); }
    public double StatusSize { get => GetValue(StatusSizeProperty); set => SetValue(StatusSizeProperty, value); }
    public Thickness Padding { get => GetValue(PaddingProperty); set => SetValue(PaddingProperty, value); }
    public double Spacing { get => GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    public event EventHandler<RoutedEventArgs>? SendStatusClick
    {
        add => AddHandler(SendStatusClickEvent, value);
        remove => RemoveHandler(SendStatusClickEvent, value);
    }

    private bool HasReceipt => IsDelivered || IsRead;
    private bool HasStatus => IsSending || IsSendFailed;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == TimeProperty || change.Property == FontSizeProperty
            || change.Property == FontFamilyProperty || change.Property == ForegroundProperty)
            _text = null;
        else if (change.Property == IsSendFailedProperty)
            Cursor = IsSendFailed ? new Cursor(StandardCursorType.Hand) : null;
    }

    private FormattedText? GetText()
    {
        if (string.IsNullOrEmpty(Time))
            return null;
        return _text ??= new FormattedText(Time, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily), FontSize, Foreground ?? Brushes.Gray);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0, height = 0;
        int parts = 0;

        void Add(double partWidth, double partHeight)
        {
            if (parts++ > 0)
                width += Spacing;
            width += partWidth;
            height = Math.Max(height, partHeight);
        }

        if (GetText() is { } text)
            Add(text.WidthIncludingTrailingWhitespace, text.Height);
        if (HasReceipt)
            Add(ReceiptSize, ReceiptSize);
        if (HasStatus)
            Add(StatusSize, StatusSize);

        if (parts == 0)
            return default;
        var padding = Padding;
        return new Size(width + padding.Left + padding.Right, height + padding.Top + padding.Bottom);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var padding = Padding;
        double x = padding.Left;
        double innerHeight = Math.Max(0, finalSize.Height - padding.Top - padding.Bottom);
        bool first = true;

        Rect Place(double partWidth, double partHeight)
        {
            if (!first)
                x += Spacing;
            first = false;
            var rect = new Rect(x, padding.Top + (innerHeight - partHeight) / 2, partWidth, partHeight);
            x += partWidth;
            return rect;
        }

        _timeRect = GetText() is { } text ? Place(text.WidthIncludingTrailingWhitespace, text.Height) : default;
        _receiptRect = HasReceipt ? Place(ReceiptSize, ReceiptSize) : default;
        _statusRect = HasStatus ? Place(StatusSize, StatusSize) : default;
        return finalSize;
    }

    public override void Render(DrawingContext context)
    {
        var foreground = Foreground ?? Brushes.Gray;

        if (GetText() is { } text)
            context.DrawText(text, _timeRect.Position);

        if (HasReceipt)
        {
            var icon = IsRead ? ReadIcon : SentIcon;
            if (icon != null)
                context.DrawImage(icon, _receiptRect);
            else
                DrawGlyph(context, _receiptRect, IsRead ? TwoChecks : OneCheck, null,
                    new Pen(IsRead ? ReadBrush ?? foreground : foreground, 2.2,
                        lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round));
        }

        if (IsSendFailed)
        {
            using (context.PushTransform(GlyphTransform(_statusRect)))
            {
                context.DrawEllipse(FailedBrush, null, new Rect(0, 0, GlyphBox, GlyphBox));
                context.DrawGeometry(null, ExclamationPen, Exclamation);
            }
        }
        else if (IsSending)
        {
            DrawGlyph(context, _statusRect, Clock, null,
                new Pen(foreground, 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round));
        }
    }

    private static void DrawGlyph(DrawingContext context, Rect rect, Geometry geometry, IBrush? fill, IPen pen)
    {
        using (context.PushTransform(GlyphTransform(rect)))
            context.DrawGeometry(fill, pen, geometry);
    }

    private static Matrix GlyphTransform(Rect rect)
    {
        double scale = Math.Min(rect.Width, rect.Height) / GlyphBox;
        return Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(rect.X, rect.Y);
    }

    // The whole box answers the pointer, for the tooltip and the menu, not only the strokes drawn in it
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (e.InitialPressMouseButton != MouseButton.Left || !IsSendFailed
            || !_statusRect.Inflate(2).Contains(e.GetPosition(this)))
            return;

        var click = new RoutedEventArgs(SendStatusClickEvent, this);
        RaiseEvent(click);
        // Where nobody takes the click (the mobile row opens its menu on any tap) the tap goes on
        e.Handled = click.Handled;
    }
}
