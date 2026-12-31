using Avalonia.Controls;
using Avalonia.Media;

namespace Client.Views.Overlay;

/// <summary>Makes a part of the overlay larger or smaller as a whole, whatever the scale of the monitor is.</summary>
internal sealed class ScaledContent : LayoutTransformControl
{
    private readonly ScaleTransform _transform = new();

    public ScaledContent()
    {
        LayoutTransform = _transform;
    }

    /// <summary>1 is the size it was drawn for.</summary>
    public double Scale
    {
        get => _transform.ScaleX;
        set
        {
            _transform.ScaleX = value;
            _transform.ScaleY = value;
        }
    }
}
