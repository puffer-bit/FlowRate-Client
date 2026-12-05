using Shared.Validation;
using SkiaSharp;

namespace Client.Images;

/// <summary>An avatar ready for <c>ICoordinatorSession.SetAvatar</c>: the encoded picture and its type.</summary>
public sealed record AvatarFile(byte[] Content, string MimeType);

/// <summary>
/// Makes an avatar of an image as the desktop client does, with SkiaSharp: a still image is cut square from its
/// middle and encoded as a WebP of <see cref="Side"/> pixels; an animation goes as it is, when the server takes it.
/// </summary>
public static class SkiaAvatars
{
    /// <summary>Enough for the largest avatar, 96 px, on a high density screen.</summary>
    public const int Side = 256;

    public const string MimeType = "image/webp";
    private const int Quality = 85;

    // A picked image is decoded to at most this before its middle is cut out, so a long one keeps a sharp middle
    internal const int PickedMaxSide = 2048;

    /// <summary>An image made an avatar, or why it cannot be one.</summary>
    public static Task<(AvatarFile? Avatar, AvatarRejection Rejection)> PrepareAsync(Func<Task<Stream>> openContent) =>
        ImageDecoding.RunAsync(async () =>
        {
            using var prepared = Prepare(await ReadAllAsync(openContent));
            return (prepared.Avatar, prepared.Rejection);
        });

    /// <summary>An avatar with what it shows: the square, or the frames of an animation.</summary>
    internal sealed record Prepared(AvatarFile? Avatar, AvatarRejection Rejection, SKBitmap? Square = null,
        SkiaImages.Animation? Animation = null) : IDisposable
    {
        public void Dispose()
        {
            Square?.Dispose();
            Animation?.Dispose();
        }
    }

    internal static Prepared Prepare(byte[] bytes)
    {
        if (PrepareAnimated(bytes) is { } animated)
            return animated;

        using var content = new MemoryStream(bytes, writable: false);
        using var decoded = SkiaImages.Decode(content, PickedMaxSide);
        if (decoded == null)
            return new Prepared(null, AvatarRejection.NotAnImage);

        var square = SkiaImages.CropSquare(decoded.Bitmap, Side);
        if (Encode(square) is not { } avatar)
        {
            square.Dispose();
            return new Prepared(null, AvatarRejection.NotAnImage);
        }

        return new Prepared(avatar, AvatarRejection.None, square);
    }

    /// <summary>A square of <see cref="Side"/> pixels as an avatar.</summary>
    internal static AvatarFile? Encode(SKBitmap square)
    {
        using var encoded = square.Encode(SKEncodedImageFormat.Webp, Quality);
        return encoded == null ? null : new AvatarFile(encoded.ToArray(), MimeType);
    }

    /// <summary>Null when the file is not an animation, which is then made still like any other image.</summary>
    private static Prepared? PrepareAnimated(byte[] bytes)
    {
        using var codec = SKCodec.Create(new MemoryStream(bytes, writable: false));
        if (codec is not { FrameCount: > 1 } || SkiaImages.MimeTypeOf(codec.EncodedFormat) is not
                { } mimeType || !Limits.ChatImageMimeTypes.Contains(mimeType))
            return null;

        if (bytes.Length > Limits.AvatarMaxSize)
            return new Prepared(null, AvatarRejection.AnimationTooLarge);

        // Shown as a whole, not cut square: the avatar fills its circle with the middle of it anyway
        var animation = SkiaImages.DecodeAnimation(codec, Side);
        return animation == null ? null : new Prepared(new AvatarFile(bytes, mimeType), AvatarRejection.None, null, animation);
    }

    /// <summary>
    /// The file in memory: an animation is uploaded byte for byte, and the decoder goes back and forth in it.
    /// </summary>
    internal static async Task<byte[]> ReadAllAsync(Func<Task<Stream>> openContent)
    {
        await using var content = await openContent();
        using var buffered = new MemoryStream();
        await content.CopyToAsync(buffered);
        return buffered.ToArray();
    }
}
