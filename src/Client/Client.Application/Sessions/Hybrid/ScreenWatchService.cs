using Client.Core.Media;
using Shared.Models.Media;

namespace Client.Application.Sessions.Hybrid;

public sealed class ScreenWatchService : IScreenWatchService
{
    private readonly Lock _lock = new();
    private readonly HashSet<(int SessionId, int UserId)> _watched = [];

    // The cameras that are on, with whether each is shown
    private readonly Dictionary<(int SessionId, int UserId), bool> _cameras = [];

    // The pictures this device cannot show
    private readonly Dictionary<(int SessionId, int UserId, MediaSourceType Source), (VideoWatchBlock, VideoCodec)> _blocks = [];

    public event Action<int, int>? BlockChanged;

    public event Action<int, int, bool>? Changed;

    public event Action<int, int, bool>? Requested;

    public event Action<int, int>? CameraChanged;

    public event Action<int, int, bool>? CameraRequested;

    public bool IsWatching(int sessionId, int userId)
    {
        lock (_lock)
            return _watched.Contains((sessionId, userId));
    }

    public void Set(int sessionId, int userId, bool isWatching)
    {
        bool isChanged;

        lock (_lock)
            isChanged = isWatching ? _watched.Add((sessionId, userId)) : _watched.Remove((sessionId, userId));

        if (isChanged)
            Changed?.Invoke(sessionId, userId, isWatching);
    }

    public void Clear(int sessionId)
    {
        List<(int SessionId, int UserId)> released;
        List<(int SessionId, int UserId)> cameras;

        lock (_lock)
        {
            released = _watched.Where(item => item.SessionId == sessionId).ToList();
            _watched.ExceptWith(released);
            cameras = _cameras.Keys.Where(item => item.SessionId == sessionId).ToList();
            foreach (var camera in cameras)
                _cameras.Remove(camera);
        }

        foreach (var (_, userId) in released)
            Changed?.Invoke(sessionId, userId, false);

        foreach (var (_, userId) in cameras)
            CameraChanged?.Invoke(sessionId, userId);
    }

    public void Request(int sessionId, int userId, bool isWatching) =>
        Requested?.Invoke(sessionId, userId, isWatching);

    public (bool IsOn, bool IsWatched) GetCamera(int sessionId, int userId)
    {
        lock (_lock)
            return _cameras.TryGetValue((sessionId, userId), out var isWatched) ? (true, isWatched) : (false, false);
    }

    public void SetCamera(int sessionId, int userId, bool isOn, bool isWatched)
    {
        bool isChanged;

        lock (_lock)
        {
            var key = (sessionId, userId);
            if (!isOn)
                isChanged = _cameras.Remove(key);
            else
            {
                isChanged = !_cameras.TryGetValue(key, out var previous) || previous != isWatched;
                _cameras[key] = isWatched;
            }
        }

        if (isChanged)
            CameraChanged?.Invoke(sessionId, userId);
    }

    public (VideoWatchBlock Block, VideoCodec Codec) GetBlock(int sessionId, int userId, MediaSourceType source)
    {
        lock (_lock)
            return _blocks.GetValueOrDefault((sessionId, userId, source));
    }

    public void SetBlock(int sessionId, int userId, MediaSourceType source, VideoWatchBlock block, VideoCodec codec)
    {
        var key = (sessionId, userId, source);

        lock (_lock)
        {
            if (block == VideoWatchBlock.None)
            {
                if (!_blocks.Remove(key))
                    return;
            }
            else
            {
                if (_blocks.TryGetValue(key, out var previous) && previous == (block, codec))
                    return;
                _blocks[key] = (block, codec);
            }
        }

        BlockChanged?.Invoke(sessionId, userId);
    }

    public void RequestCamera(int sessionId, int userId, bool isWatching) =>
        CameraRequested?.Invoke(sessionId, userId, isWatching);
}
