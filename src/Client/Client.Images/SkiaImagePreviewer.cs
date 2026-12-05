using System.Runtime.InteropServices;
using Client.Application.Ports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;

namespace Client.Images;

/// <summary>
/// The reduced copy an image of a message is sent with: at most 640 pixels on its longer side, WebP, turned the way
/// the metadata of the image says. The desktop client makes the same.
/// </summary>
public sealed partial class SkiaImagePreviewer : IImagePreviewer
{
    // The longer side of the reduced copy a message shows; the original is fetched to see more
    internal const int PreviewSide = 640;
    private const int PreviewQuality = 80;

    private readonly ILogger<SkiaImagePreviewer> _logger;

    public SkiaImagePreviewer(ILogger<SkiaImagePreviewer>? logger = null) =>
        _logger = logger ?? NullLogger<SkiaImagePreviewer>.Instance;

    public Task<ImagePreview?> CreateAsync(Func<Task<Stream>> openContent, CancellationToken cancellationToken = default) =>
        ImageDecoding.RunAsync(async () =>
        {
            try
            {
                await using var content = await OpenSeekableAsync(openContent, cancellationToken);
                using var decoded = SkiaImages.Decode(content, PreviewSide);
                if (decoded == null || SkiaImages.MimeTypeOf(decoded.Format) is not { } mimeType)
                    return null;

                using var encoded = decoded.Bitmap.Encode(SKEncodedImageFormat.Webp, PreviewQuality);
                return encoded == null
                    ? null
                    : new ImagePreview(mimeType, decoded.Width, decoded.Height, encoded.ToArray(), "image/webp");
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogDecodeFailed(exception);
                return null;
            }
        }, cancellationToken);

    public Task<ImagePreview?> CreateAsync(VideoFrameImage frame, CancellationToken cancellationToken = default) =>
        ImageDecoding.RunAsync(() =>
        {
            try
            {
                var bitmap = new SKBitmap(new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888,
                    SKAlphaType.Opaque));
                Marshal.Copy(frame.Bgra, 0, bitmap.GetPixels(), Math.Min(frame.Bgra.Length, bitmap.ByteCount));
                using var turned = SkiaImages.Turn(bitmap, frame.Rotation switch
                {
                    90 => SKEncodedOrigin.RightTop,
                    180 => SKEncodedOrigin.BottomRight,
                    270 => SKEncodedOrigin.LeftBottom,
                    _ => SKEncodedOrigin.TopLeft
                });
                using var encoded = turned.Encode(SKEncodedImageFormat.Webp, PreviewQuality);
                return encoded == null
                    ? null
                    : new ImagePreview("image/webp", turned.Width, turned.Height, encoded.ToArray(), "image/webp");
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogDecodeFailed(exception);
                return null;
            }
        }, cancellationToken);

    /// <summary>
    /// The decoder goes back and forth in the content; a source that cannot is read into memory first.
    /// </summary>
    private static async Task<Stream> OpenSeekableAsync(Func<Task<Stream>> openContent, CancellationToken cancellationToken)
    {
        var content = await openContent();
        if (content.CanSeek)
            return content;

        await using (content)
        {
            var buffered = new MemoryStream();
            await content.CopyToAsync(buffered, cancellationToken);
            buffered.Position = 0;
            return buffered;
        }
    }

    [LoggerMessage(LogLevel.Debug, "An image could not be decoded")]
    private partial void LogDecodeFailed(Exception exception);
}
