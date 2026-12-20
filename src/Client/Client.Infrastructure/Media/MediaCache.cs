using System.Globalization;
using Client.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Client.Infrastructure.Media;

/// <summary>
/// Keeps media in a directory, a subdirectory per coordinator. A file is written under a
/// temporary name and renamed when complete, so an incomplete download is never found.
/// </summary>
public sealed partial class MediaCache : IMediaCache
{
    public const string FolderName = "MediaCache";
    public const long DefaultSizeLimit = 512L * 1024 * 1024;

    private const string TemporaryExtension = ".part";

    // Trimming walks the whole directory, so it runs once per this many bytes written
    private const long TrimInterval = 32L * 1024 * 1024;

    private readonly string _directory;
    private long _sizeLimit;
    private readonly ILogger<MediaCache> _logger;
    private readonly Lock _trimLock = new();
    // Attachments being downloaded piece by piece, by their data file; trimming leaves them alone
    private readonly Dictionary<string, PartialMediaFile> _partials = new(StringComparer.Ordinal);
    private long _writtenSinceTrim;

    public MediaCache(string directory, ILogger<MediaCache> logger, long sizeLimit = DefaultSizeLimit)
    {
        _directory = directory;
        _sizeLimit = sizeLimit;
        _logger = logger;

        // What an earlier run left: unfinished files, and more than the limit if it was lowered
        _writtenSinceTrim = TrimInterval;
    }

    public long SizeLimit
    {
        get => Interlocked.Read(ref _sizeLimit);
        set
        {
            // Less room than before: what does not fit anymore goes now, not after the next download
            if (Interlocked.Exchange(ref _sizeLimit, value) > value)
                _ = Task.Run(Trim);
        }
    }

    public Task<long> GetSizeAsync() => Task.Run(() =>
    {
        try
        {
            return Directory.Exists(_directory)
                ? new DirectoryInfo(_directory).EnumerateFiles("*", SearchOption.AllDirectories)
                    .Where(file => !IsTemporary(file))
                    .Sum(file => file.Length)
                : 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return 0L;
        }
    });

    public Task ClearAsync() => Task.Run(() =>
    {
        if (!Directory.Exists(_directory))
            return;

        try
        {
            // A download in progress keeps its unfinished file and is kept when it ends
            foreach (var file in new DirectoryInfo(_directory).EnumerateFiles("*", SearchOption.AllDirectories)
                         .Where(file => !IsTemporary(file) && !IsOpenPartial(file)))
                TryDelete(file.FullName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogTrimFailed(exception);
        }
    });

    public string? Find(string coordinatorInstanceId, int imageId, bool preview) =>
        Find(PathOf(coordinatorInstanceId, imageId, preview));

    public string? FindAvatar(string coordinatorInstanceId, string avatarId) =>
        Find(PathOfAvatar(coordinatorInstanceId, avatarId));

    public Task<string?> StoreAsync(string coordinatorInstanceId, int imageId, bool preview,
        Func<Stream, Task<bool>> write) =>
        StoreAsync(PathOf(coordinatorInstanceId, imageId, preview), write);

    public Task<string?> StoreAvatarAsync(string coordinatorInstanceId, string avatarId,
        Func<Stream, Task<bool>> write) =>
        StoreAsync(PathOfAvatar(coordinatorInstanceId, avatarId), write);

    public string? FindLinkPreviewImage(string coordinatorInstanceId, int previewId) =>
        Find(PathOfLinkPreview(coordinatorInstanceId, previewId));

    public Task<string?> StoreLinkPreviewImageAsync(string coordinatorInstanceId, int previewId,
        Func<Stream, Task<bool>> write) =>
        StoreAsync(PathOfLinkPreview(coordinatorInstanceId, previewId), write);

    public string? FindFilePreview(string coordinatorInstanceId, int fileId) =>
        Find(PathOfFilePreview(coordinatorInstanceId, fileId));

    public Task<string?> StoreFilePreviewAsync(string coordinatorInstanceId, int fileId,
        Func<Stream, Task<bool>> write) =>
        StoreAsync(PathOfFilePreview(coordinatorInstanceId, fileId), write);

    public string? FindFile(string coordinatorInstanceId, int fileId, string fileName) =>
        Find(PathOfFile(coordinatorInstanceId, fileId, fileName));

    public Task<string?> StoreFileAsync(string coordinatorInstanceId, int fileId, string fileName,
        Func<Stream, Task<bool>> write) =>
        StoreAsync(PathOfFile(coordinatorInstanceId, fileId, fileName), write, namedFile: true);

    public IPartialMediaFile? OpenPartialFile(string coordinatorInstanceId, int fileId, string fileName, long length)
    {
        var complete = PathOfFile(coordinatorInstanceId, fileId, fileName);
        var data = PathOf(coordinatorInstanceId, fileId.ToString(CultureInfo.InvariantCulture) + ".stream");
        if (complete == null || data == null || length <= 0)
            return null;

        lock (_partials)
        {
            if (_partials.TryGetValue(data, out var open) && open.TryAddUser())
                return new PartialMediaFile.Lease(open, ClosePartial);

            try
            {
                var file = new PartialMediaFile(data, complete, length, AddWritten);
                _partials[data] = file;
                return new PartialMediaFile.Lease(file, ClosePartial);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                LogStoreFailed(exception, data);
                return null;
            }
        }
    }

    private void ClosePartial(PartialMediaFile file)
    {
        lock (_partials)
        {
            if (_partials.TryGetValue(file.DataPath, out var open) && ReferenceEquals(open, file))
                _partials.Remove(file.DataPath);
        }
    }

    private void AddWritten(long written)
    {
        if (Interlocked.Add(ref _writtenSinceTrim, written) >= TrimInterval)
            _ = Task.Run(Trim);
    }

    private bool IsOpenPartial(FileInfo file)
    {
        lock (_partials)
        {
            var path = file.FullName;
            return _partials.ContainsKey(path)
                || path.EndsWith(".map", StringComparison.Ordinal) && _partials.ContainsKey(path[..^4]);
        }
    }

    private static string? Find(string? path)
    {
        if (path == null || !File.Exists(path))
            return null;

        try
        {
            // The time of the last use is what trimming goes by
            File.SetLastAccessTimeUtc(path, DateTime.UtcNow);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The access time only orders trimming; an untouched file still works
        }

        return path;
    }

    private async Task<string?> StoreAsync(string? path, Func<Stream, Task<bool>> write, bool namedFile = false)
    {
        if (path == null)
            return null;

        // Named attachments can themselves end in .part; their temporary downloads live outside the .file directory.
        var temporary = namedFile
            ? Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(path)!)!, $"{Guid.NewGuid():N}{TemporaryExtension}")
            : $"{path}.{Guid.NewGuid():N}{TemporaryExtension}";
        try
        {
            long written;
            bool complete;
            await using (var stream = await Task.Run(() =>
                         {
                             Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                             return new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                                 81920, FileOptions.Asynchronous);
                         }))
            {
                complete = await write(stream);
                written = stream.Length;
            }

            if (!complete)
            {
                await Task.Run(() => File.Delete(temporary));
                return null;
            }

            await Task.Run(() => File.Move(temporary, path, overwrite: true));

            AddWritten(written);

            return path;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogStoreFailed(exception, path);
            await Task.Run(() => TryDelete(temporary));
            return null;
        }
        catch
        {
            await Task.Run(() => TryDelete(temporary));
            throw;
        }
    }

    /// <summary>
    /// Deletes the files used longest ago until the cache fits its limit, and the leftovers of
    /// writes that never finished.
    /// </summary>
    internal void Trim()
    {
        if (!_trimLock.TryEnter())
            return;

        try
        {
            Interlocked.Exchange(ref _writtenSinceTrim, 0);
            if (!Directory.Exists(_directory))
                return;

            var files = new DirectoryInfo(_directory).EnumerateFiles("*", SearchOption.AllDirectories).ToList();

            // A write in progress is younger than this
            var abandonedBefore = DateTime.UtcNow.AddHours(-1);
            foreach (var file in files.Where(f => IsTemporary(f) && f.LastWriteTimeUtc < abandonedBefore))
                TryDelete(file.FullName);

            var kept = files.Where(f => !IsTemporary(f)).ToList();
            var total = kept.Sum(f => f.Length);
            foreach (var file in kept.OrderBy(f => f.LastAccessTimeUtc))
            {
                if (total <= SizeLimit)
                    break;
                // Being played: it goes once it is closed
                if (IsOpenPartial(file))
                    continue;

                total -= file.Length;
                TryDelete(file.FullName);
                // A map without its data, or data without its map, is of no use
                if (file.Extension == ".map")
                    TryDelete(file.FullName[..^4]);
                else if (file.Extension == ".stream")
                    TryDelete(file.FullName + ".map");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogTrimFailed(exception);
        }
        finally
        {
            _trimLock.Exit();
        }
    }

    private string? PathOf(string coordinatorInstanceId, int imageId, bool preview) =>
        PathOf(coordinatorInstanceId,
            imageId.ToString(CultureInfo.InvariantCulture) + (preview ? ".preview" : ".original"));

    // Files are numbered apart from images, so their frames do not share the ".preview" of images
    private string? PathOfFilePreview(string coordinatorInstanceId, int fileId) =>
        PathOf(coordinatorInstanceId, fileId.ToString(CultureInfo.InvariantCulture) + ".poster");

    private string? PathOfLinkPreview(string coordinatorInstanceId, int previewId) =>
        PathOf(coordinatorInstanceId, previewId.ToString(CultureInfo.InvariantCulture) + ".link");

    private string? PathOfAvatar(string coordinatorInstanceId, string avatarId) =>
        avatarId.Length > 0 && avatarId.All(char.IsAsciiLetterOrDigit)
            ? PathOf(coordinatorInstanceId, avatarId + ".avatar")
            : null;

    private string? PathOfFile(string coordinatorInstanceId, int fileId, string fileName)
    {
        var directory = PathOf(coordinatorInstanceId, fileId.ToString(CultureInfo.InvariantCulture) + ".file");
        if (directory == null)
            return null;

        string name = Path.GetFileName(fileName.Replace('\\', '/'));
        foreach (char invalid in Path.GetInvalidFileNameChars())
            name = name.Replace(invalid, '_');
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..")
            name = "attachment";

        return Path.Combine(directory, name);
    }

    private string? PathOf(string coordinatorInstanceId, string fileName)
    {
        // The id comes from the server and becomes a directory name
        if (coordinatorInstanceId.Length == 0 || !coordinatorInstanceId.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            return null;

        return Path.Combine(_directory, coordinatorInstanceId, fileName);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A file that cannot be deleted now is left for a later cleanup
        }
    }

    private static bool IsTemporary(FileInfo file) => file.Extension == TemporaryExtension
        && file.Directory?.Name.EndsWith(".file", StringComparison.Ordinal) != true;

    [LoggerMessage(LogLevel.Warning, "The image was not kept as {Path}")]
    private partial void LogStoreFailed(Exception exception, string path);

    [LoggerMessage(LogLevel.Warning, "Removing images from the media cache failed")]
    private partial void LogTrimFailed(Exception exception);
}
