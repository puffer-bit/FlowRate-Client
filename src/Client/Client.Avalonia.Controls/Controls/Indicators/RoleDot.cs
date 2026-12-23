using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace Client.Avalonia.Controls.Indicators;

/// <summary>
/// The dot of a role in its color, 0xRRGGBB; a role without a color gets the color of the text.
/// The size is the one the place gives it, 10 px when it gives none.
/// </summary>
public sealed class RoleDot : Ellipse
{
    public static readonly StyledProperty<int?> RoleColorProperty =
        AvaloniaProperty.Register<RoleDot, int?>(nameof(RoleColor));

    public int? RoleColor { get => GetValue(RoleColorProperty); set => SetValue(RoleColorProperty, value); }

    public RoleDot()
    {
        Width = 10;
        Height = 10;
        VerticalAlignment = VerticalAlignment.Center;
        Update();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == RoleColorProperty)
            Update();
    }

    private void Update()
    {
        if (RoleColor is { } rgb)
            Fill = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        else
            this.Bind(FillProperty, this.GetResourceObservable("PrimaryTextBrush"));
    }
}
