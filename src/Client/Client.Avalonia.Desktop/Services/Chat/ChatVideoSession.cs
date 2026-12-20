using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Client.Core.Media;
using Microsoft.Extensions.Logging;
using Avalonia.Threading;
using Client.GStreamer.Video;
using Client.Application.Attenuation;
using Client.Application.Ports.Repositories;
using Client.ViewModels.Sessions.Chat;

namespace Client.Services.Chat;

/// <summary>Owns video playback independently of virtualized message cards. Accessed on the UI thread.</summary>
public sealed class ChatVideoSession : IDisposable, IChatVideoSession
{
    // A paused video keeps its decoder this long, one played to the end a little
    private static readonly TimeSpan PausedLifetime = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan EndedLifetime = TimeSpan.FromSeconds(5);

    private readonly IAudioSettingsRepository? _settings;
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private readonly ILogger<ChatVideoSession>? _logger;
    private readonly DispatcherTimer _timer;
    private Task? _initialization;
    private ChatVideoPlayback? _playback;
    // Where the video was when its player was released; the source and the last picture stay
    private (double Position, bool Ended)? _parked;
    // Kept for the player opened again, until it knows the duration itself
    private double _knownDuration;
    private long? _idleSince;
    private CancellationTokenSource? _loading;
    private (string Coordinator, int FileId)? _key;
    private bool _disposed;
    private readonly ChatMediaPlayback? _global;
    private readonly AttenuationFollower _attenuation;

    public event Action? Changed;
    public double Volume { get; private set; } = 1;
    public bool IsLoading => _loading != null;
    /// <summary>True while a video that plays as it downloads waits for its bytes.</summary>
    public bool IsBuffering => _playback?.IsWaiting == true;
    /// <summary>The share of a video that plays as it downloads kept so far, or null for a cached one.</summary>
    public double? StreamProgress => _source?.Download?.Progress;
    /// <summary>False when nothing plays, and when a video paused or ended long ago let its player go.</summary>
    public bool HasPlayer => _playback != null;
    public bool IsPlaying => _playback?.IsPlaying == true;
    public bool HasError { get; private set; }
    public double Position => _parked is { } parked ? parked.Ended ? _knownDuration : parked.Position
        : _playback is { HasEnded: true } ended ? ended.Duration : _playback?.Position ?? 0;
    public double Duration => _playback is { Duration: > 0 } playback ? playback.Duration : _knownDuration;

    public event Action<RawVideoFrame>? FrameReady;
    private readonly object _frameLock = new();
    // The last picture, for redisplay after the presenter moves: a reference to a YUV frame, or a copy of BGRA pixels
    private GpuVideoFrame? _lastGpu;
    private byte[]? _lastPixels;
    private RawVideoFrame _lastFrame;
    private ChatPlaybackSource? _source;
    private ChatFileVM? _file;

    private void DeliverFrame(RawVideoFrame frame)
    {
        lock (_frameLock)
        {
            if (frame.Gpu != null)
            {
                _lastGpu?.Dispose();
                _lastGpu = frame.Gpu.Retain();
                _lastPixels = null;
            }
            else
            {
                _lastGpu?.Dispose();
                _lastGpu = null;
                var length = checked(frame.Stride * frame.Height);
                if (_lastPixels?.Length != length)
                    _lastPixels = new byte[length];
                Marshal.Copy(frame.DataPtr, _lastPixels, 0, length);
            }
            _lastFrame = frame;
            FrameReady?.Invoke(frame);
        }
    }

    // Restores the paused picture after its presenter moves between windows.
    public void RedisplayFrame()
    {
        lock (_frameLock)
        {
            if (_lastGpu != null)
            {
                FrameReady?.Invoke(_lastFrame with { DataPtr = IntPtr.Zero, Gpu = _lastGpu });
                return;
            }
            if (_lastPixels == null)
                return;
            var pinned = GCHandle.Alloc(_lastPixels, GCHandleType.Pinned);
            try { FrameReady?.Invoke(_lastFrame with { DataPtr = pinned.AddrOfPinnedObject() }); }
            finally { pinned.Free(); }
        }
    }

    private void ClearLastFrame()
    {
        lock (_frameLock)
        {
            _lastGpu?.Dispose();
            _lastGpu = null;
            _lastPixels = null;
        }
    }

    // The OpenGL presenter could not show YUV frames after all: the same video continues as BGRA.
    private void OnSurfaceFailed(VideoSurfaceKinds kinds)
    {
        if ((kinds & VideoSurfaceKinds.YuvMemory) == 0)
            return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || _playback is not { DeliversYuv: true } playback || _source == null)
                return;
            // Without a duration the position is not reachable
            var (position, playing) = (playback.Duration > 0 ? playback.Position : 0, playback.IsPlaying);
            _playback = null;
            playback.Dispose();
            ClearLastFrame();
            try
            {
                _playback = Open(_source, PlaybackVolume, position, playing);
                Refresh();
            }
            catch (Exception exception) { Fail(exception); }
        });
    }

    public ChatVideoSession(IAudioSettingsRepository? settings, ILogger<ChatVideoSession>? logger = null, ChatMediaPlayback? global = null,
        IAttenuationController? attenuation = null)
    {
        _global = global;
        _attenuation = new AttenuationFollower(attenuation, AttenuationTarget.Media,
            action => Dispatcher.UIThread.Post(action), ApplyAttenuation);
        _settings = settings;
        _logger = logger;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) => Refresh();
        VideoSurfaceSupport.Failed += OnSurfaceFailed;
    }

    public bool IsCurrent(ChatFileVM? file) => file != null && _key == file.PlaybackKey;

    /// <summary>The volume the user chose, made quieter while someone speaks.</summary>
    private double PlaybackVolume => Volume * _attenuation.Factor;

    private void ApplyAttenuation()
    {
        try { _playback?.SetVolume(PlaybackVolume); }
        catch (Exception exception) { Fail(exception); }
    }

    public Task InitializeAsync() => _initialization ??= LoadVolumeAsync();

    private async Task LoadVolumeAsync()
    {
        if (_settings == null)
            return;
        try
        {
            var volume = await _settings.GetChatVideoVolumeAsync();
            Volume = double.IsFinite(volume) ? Math.Clamp(volume, 0, 1) : 1;
        }
        catch (Exception exception) { _logger?.LogWarning(exception, "Could not load chat video volume."); }
        if (!_disposed)
            Changed?.Invoke();
    }

    public async Task SetVolumeAsync(double volume)
    {
        await InitializeAsync();
        if (_disposed)
            return;
        Volume = double.IsFinite(volume) ? Math.Clamp(volume, 0, 1) : 1;
        try { _playback?.SetVolume(PlaybackVolume); }
        catch (Exception exception) { Fail(exception); }
        Changed?.Invoke();

        if (_settings == null)
            return;

        // Serialize writes so an older slider release cannot overwrite a newer one.
        var savedVolume = Volume;
        await _saveLock.WaitAsync();
        try { await _settings.UpdateChatVideoVolumeAsync(savedVolume); }
        catch (Exception exception) { _logger?.LogWarning(exception, "Could not save chat video volume."); }
        finally { _saveLock.Release(); }
    }

    public async Task ToggleAsync(ChatFileVM file)
    {
        if (_disposed)
            return;
        if (IsCurrent(file) && IsLoading)
        {
            Stop();
            return;
        }
        if (IsCurrent(file) && _playback != null)
        {
            try
            {
                _playback.SetPlaying(!_playback.IsPlaying);
                Refresh();
            }
            catch (Exception exception) { Fail(exception); }
            return;
        }
        if (IsCurrent(file) && _parked is { } parked)
        {
            try { Unpark(parked.Ended ? 0 : parked.Position); }
            catch (Exception exception) { Fail(exception); }
            return;
        }

        Stop();
        if (_global != null && !_global.Begin(this, file))
            return;
        _key = file.PlaybackKey;
        using var cancellation = new CancellationTokenSource();
        _loading = cancellation;
        Changed?.Invoke();
        try
        {
            await InitializeAsync();
            // Another video card may have changed the saved volume since this one was attached.
            await LoadVolumeAsync();
            cancellation.Token.ThrowIfCancellationRequested();
            var source = await file.OpenPlaybackAsync(cancellation.Token);
            if (cancellation.IsCancellationRequested)
            {
                source?.Dispose();
                cancellation.Token.ThrowIfCancellationRequested();
            }
            if (source == null)
            {
                Stop();
                return;
            }
            _source = source;
            _file = file;
            _playback = Open(source, PlaybackVolume);
            _timer.Start();
            Refresh();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { /* Cancelled on purpose: nothing is left to do */ }
        catch (Exception exception)
        {
            if (ReferenceEquals(_loading, cancellation))
                Fail(exception);
        }
        finally
        {
            if (ReferenceEquals(_loading, cancellation))
            {
                _loading = null;
                Changed?.Invoke();
            }
        }
    }

    public void Seek(ChatFileVM file, double position)
    {
        if (!IsCurrent(file))
            return;
        try
        {
            _idleSince = null;
            // A paused player shows no new picture after a seek either, so it is opened on Play
            if (_parked != null)
                _parked = (Math.Clamp(position, 0, _knownDuration), false);
            else
                _playback?.Seek(position);
            Changed?.Invoke();
        }
        catch (Exception exception) { Fail(exception); }
    }

    private void Refresh()
    {
        try { _playback?.Update(); }
        catch (Exception exception) { Fail(exception); }
        ParkIfIdle();
        Changed?.Invoke();
    }

    private void ParkIfIdle()
    {
        if (_playback is not { IsPlaying: false, Duration: > 0 } playback)
        {
            _idleSince = null;
            return;
        }
        _idleSince ??= Environment.TickCount64;
        if (Environment.TickCount64 - _idleSince < (playback.HasEnded ? EndedLifetime : PausedLifetime).TotalMilliseconds)
            return;

        _timer.Stop();
        _idleSince = null;
        _knownDuration = playback.Duration;
        _parked = (playback.Position, playback.HasEnded);
        _playback = null;
        playback.Dispose();
    }

    private void Unpark(double position)
    {
        if (_source == null)
            return;
        _parked = null;
        _playback = Open(_source, PlaybackVolume, position);
        _timer.Start();
        Refresh();
    }

    private ChatVideoPlayback Open(ChatPlaybackSource source, double volume, double startAt = 0, bool play = true) =>
        source.Download is { } download
            ? new ChatVideoPlayback(download, source.FileName, DeliverFrame, volume, startAt, play)
            : new ChatVideoPlayback(source.Path!, DeliverFrame, volume, startAt, play);

    private void Fail(Exception exception)
    {
        _logger?.LogWarning(exception, "Chat video playback failed.");
        if (_source?.Download?.Failure is { } failure)
            _file?.ReportPlaybackFailure(failure);
        ReleasePlayback();
        HasError = true;
        Changed?.Invoke();
    }

    private void ReleasePlayback()
    {
        _loading?.Cancel();
        _loading = null;
        _timer.Stop();
        _playback?.Dispose();
        _playback = null;
        _parked = null;
        _knownDuration = 0;
        _idleSince = null;
        // After the player, which may still be reading from it
        _source?.Dispose();
        _source = null;
        _file = null;
        ClearLastFrame();
    }

    public void Stop()
    {
        ReleasePlayback();
        _key = null;
        HasError = false;
        _global?.End(this);
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _disposed = true;
        _attenuation.Dispose();
        VideoSurfaceSupport.Failed -= OnSurfaceFailed;
        Stop();
    }
}
