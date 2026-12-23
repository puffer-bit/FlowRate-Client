using Client.Images;
using SkiaSharp;
using Xunit;

namespace Client.Application.Tests;

public sealed class SkiaAvatarsTests
{
    private static Func<Task<Stream>> Open(byte[] content) => () => Task.FromResult<Stream>(new MemoryStream(content));

    [Fact]
    public async Task AStillImage_IsCutSquare_AsAWebP()
    {
        using var bitmap = new SKBitmap(800, 400);
        using (var canvas = new SKCanvas(bitmap))
            canvas.Clear(SKColors.Green);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);

        var (avatar, rejection) = await SkiaAvatars.PrepareAsync(Open(png.ToArray()));

        Assert.Equal(AvatarRejection.None, rejection);
        Assert.NotNull(avatar);
        Assert.Equal(SkiaAvatars.MimeType, avatar.MimeType);
        using var codec = SKCodec.Create(new MemoryStream(avatar.Content));
        Assert.Equal(SKEncodedImageFormat.Webp, codec.EncodedFormat);
        Assert.Equal(SkiaAvatars.Side, codec.Info.Width);
        Assert.Equal(SkiaAvatars.Side, codec.Info.Height);
    }

    [Fact]
    public async Task NotAnImage_IsRejected()
    {
        var (avatar, rejection) = await SkiaAvatars.PrepareAsync(Open("not an image"u8.ToArray()));

        Assert.Null(avatar);
        Assert.Equal(AvatarRejection.NotAnImage, rejection);
    }
}
