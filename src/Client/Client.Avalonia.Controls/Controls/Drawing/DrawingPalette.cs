using Avalonia.Media;

namespace Client.Avalonia.Controls.Drawing;

/// <summary>The colours of the people who draw: the same person has the same one for everybody.</summary>
public static class DrawingPalette
{
    // Bright enough for a dark picture, and told apart from their neighbours
    private static readonly Color[] Colors =
    [
        Color.Parse("#FF5252"), Color.Parse("#40C4FF"), Color.Parse("#FFD740"), Color.Parse("#69F0AE"),
        Color.Parse("#FF80AB"), Color.Parse("#FFAB40"), Color.Parse("#B388FF"), Color.Parse("#EEFF41")
    ];

    public static Color ColorOf(int userId) => Colors[(userId % Colors.Length + Colors.Length) % Colors.Length];
}
