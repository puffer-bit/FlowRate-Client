using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media;
using Client.Images;
using Client.Application.Coordinator;
using Client.Application.Ports;
using Client.Avalonia.Controls.Avatars;
using Client.Core.Chat;
using Client.Core.Users;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Client.Services;

public sealed partial class AvatarService : IAvatarService
{
    private const int Side = SkiaAvatars.Side;

    private readonly IMediaCache _cache;
    private readonly ILogger<AvatarService> _logger;

    // A bitmap lives as long as something shows it; the next one to ask decodes the kept file again
    private readonly ConcurrentDictionary<(string Coordinator, string AvatarId), WeakReference<IImage>> _pictures = new();

    // One download and one decoding per avatar at a time, however many views ask for it
    private readonly ConcurrentDictionary<(string Coordinator, string AvatarId), Task<IImage?>> _loads = new();

    private ICoordinatorSession? _session;
    private string? _coordinator;

    public AvatarService(IMediaCache cache, ILogger<AvatarService> logger)
    {
        _cache = cache;
        _logger = logger;

        UserAvatar.Loader = async (coordinator, avatarUrl) => await LoadAsync(coordinator, avatarUrl);
    }

    public void Attach(ICoordinatorSession? session)
    {
        _session = session;
        if (session != null)
            _coordinator = session.GetCurrentUser().CoordinatorInstanceId;
    }

    public Task<IImage?> LoadAsync(string? coordinatorInstanceId, string? avatarUrl)
    {
        var coordinator = coordinatorInstanceId ?? _coordinator;
        if (coordinator == null || AvatarAddress.IdOf(avatarUrl) is not { } avatarId)
            return Task.FromResult<IImage?>(null);

        var key = (coordinator, avatarId);
        if (_pictures.TryGetValue(key, out var kept) && kept.TryGetTarget(out var picture))
            return Task.FromResult<IImage?>(picture);

        return AwaitAsync(key, _loads.GetOrAdd(key, _ => Task.Run(() => ReadAsync(coordinator, avatarId))));
    }

    private async Task<IImage?> AwaitAsync((string, string) key, Task<IImage?> load)
    {
        try
        {
            return await load;
        }
        finally
        {
            // Taken out by those who waited, not by the load itself: it may end before it is put in
            _loads.TryRemove(new(key, load));
        }
    }

    public Task<AvatarEditSession?> OpenEditorAsync(Func<Task<Stream>> openContent) => ImageDecoding.RunAsync(async () =>
    {
        try
        {
            var bytes = await SkiaAvatars.ReadAllAsync(openContent);
            using var codec = SKCodec.Create(new MemoryStream(bytes, writable: false));
            if (codec == null || codec.FrameCount > 1)
                return null;
            using var decoded = SkiaImages.Decode(codec, SkiaAvatars.PickedMaxSide);
            return decoded == null ? null : new AvatarEditSession(decoded.Bitmap.Copy());
        }
        catch (Exception exception)
        {
            LogDecodeFailed(exception);
            return null;
        }
    });

    public Task<(PreparedAvatar? Avatar, AvatarRejection Rejection)> PrepareAsync(Func<Task<Stream>> openContent) =>
        ImageDecoding.RunAsync(async () =>
        {
            try
            {
                using var prepared = SkiaAvatars.Prepare(await SkiaAvatars.ReadAllAsync(openContent));
                if (prepared.Avatar is not { } avatar)
                    return (null, prepared.Rejection);

                IImage picture = prepared.Animation != null
                    ? Pictures.ToAnimatedImage(prepared.Animation)
                    : Pictures.ToBitmap(prepared.Square!);
                return (new PreparedAvatar(picture, avatar.Content, avatar.MimeType), AvatarRejection.None);
            }
            catch (Exception exception)
            {
                LogDecodeFailed(exception);
                return ((PreparedAvatar?)null, AvatarRejection.NotAnImage);
            }
        });

    private async Task<IImage?> ReadAsync(string coordinator, string avatarId)
    {
        var key = (coordinator, avatarId);
        try
        {
            var path = _cache.FindAvatar(coordinator, avatarId) ?? await FetchAsync(coordinator, avatarId);
            if (path == null)
                return null;

            var picture = await ImageDecoding.RunAsync(() =>
            {
                using var content = File.OpenRead(path);
                return Pictures.Decode(content, Side);
            });
            if (picture == null)
                return null;

            _pictures[key] = new WeakReference<IImage>(picture);
            return picture;
        }
        catch (Exception exception)
        {
            LogDecodeFailed(exception);
            return null;
        }
    }

    private async Task<string?> FetchAsync(string coordinator, string avatarId)
    {
        // Only the coordinator we are connected to can be asked
        if (_session is not { } session || _coordinator != coordinator)
            return null;

        return await _cache.StoreAvatarAsync(coordinator, avatarId, async stream =>
            await session.DownloadAvatar(avatarId, stream) == MediaTransferResult.NoError);
    }

    [LoggerMessage(LogLevel.Debug, "An avatar could not be decoded")]
    private partial void LogDecodeFailed(Exception exception);
}
