using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Client.Avalonia.Controls.Avatars;

namespace Client.Avalonia.Overlay.Preview;

/// <summary>Draws a picture for each made-up user, in place of the ones a server would give.</summary>
internal static class SampleAvatars
{
    private const int Size = 128;
    private const string Prefix = "sample:";

    private static readonly Dictionary<string, IImage> Pictures = [];

    public static void Register() => UserAvatar.Loader = (_, url) => Task.FromResult<IImage?>(Get(url));

    public static string Url(int userId) => Prefix + userId.ToString(CultureInfo.InvariantCulture);

    private static IImage Get(string url)
    {
        if (Pictures.TryGetValue(url, out var known))
            return known;

        var userId = int.Parse(url[Prefix.Length..], CultureInfo.InvariantCulture);
        return Pictures[url] = Draw(userId);
    }

    // Two hills under a sun, in colors of its own for each user
    private static RenderTargetBitmap Draw(int userId)
    {
        // The golden angle keeps the colors of neighbours apart
        var hue = userId * 137.5 % 360;
        var bitmap = new RenderTargetBitmap(new PixelSize(Size, Size));

        using var context = bitmap.CreateDrawingContext();
        context.FillRectangle(Brush(hue, 0.55, 0.75), new Rect(0, 0, Size, Size));
        context.DrawEllipse(Brush(hue + 40, 0.9, 0.85), null, new Point(32 + userId * 29 % 64, 44), 18, 18);
        context.DrawEllipse(Brush(hue, 0.5, 0.5), null, new Point(28, 124), 62, 48);
        context.DrawEllipse(Brush(hue + 20, 0.55, 0.35), null, new Point(100, 134), 66, 50);
        return bitmap;
    }

    private static SolidColorBrush Brush(double hue, double saturation, double lightness) =>
        new(HslColor.ToRgb(hue % 360, saturation, lightness));
}
