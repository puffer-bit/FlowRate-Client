using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Client.ViewModels.Sessions.Hybrid;

namespace Client.Views.Sessions.Hybrid;

/// <summary>The name of the session and the state of its connection, which opens its statistics</summary>
public sealed partial class HybridSessionHeader : UserControl
{
    public static readonly StyledProperty<bool> IsTinyProperty =
        AvaloniaProperty.Register<HybridSessionHeader, bool>(nameof(IsTiny));

    /// <summary>Whether there's no room left beside the controls: only the signal stays, the name goes</summary>
    public bool IsTiny
    {
        get => GetValue(IsTinyProperty);
        set => SetValue(IsTinyProperty, value);
    }

    public static readonly DirectProperty<HybridSessionHeader, Thickness> CardPaddingProperty =
        AvaloniaProperty.RegisterDirect<HybridSessionHeader, Thickness>(nameof(CardPadding), h => h.CardPadding);

    /// <summary>The room inside the card: tight around the lone signal when tiny</summary>
    public Thickness CardPadding => IsTiny ? new Thickness(4) : new Thickness(6, 4, 12, 4);

    public static readonly DirectProperty<HybridSessionHeader, double> RowSpacingProperty =
        AvaloniaProperty.RegisterDirect<HybridSessionHeader, double>(nameof(RowSpacing), h => h.RowSpacing);

    /// <summary>The gap between the signal and the name, gone with the name</summary>
    public double RowSpacing => IsTiny ? 0 : 6;

    private void OnSessionLogs(object? sender, RoutedEventArgs e)
    {
        if (DataContext is HybridSessionStatusBarVM session)
            HybridSessionLogsView.Open(this, session);
    }

    public HybridSessionHeader()
    {
        InitializeComponent();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IsTinyProperty)
        {
            var tiny = change.GetNewValue<bool>();
            RaisePropertyChanged(CardPaddingProperty, tiny ? new Thickness(6, 4, 12, 4) : new Thickness(4), CardPadding);
            RaisePropertyChanged(RowSpacingProperty, tiny ? 6d : 0d, RowSpacing);
        }
    }
}
