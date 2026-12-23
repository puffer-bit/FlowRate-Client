using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Application.Attenuation;
using Client.Application.Ports.Repositories;
using Client.GStreamer.Audio;
using Client.ViewModels.Sessions.Chat;
using Microsoft.Extensions.Logging;

namespace Client.Services.Chat;

/// <summary>Owns chat playback independently of virtualized message cards. Accessed on the UI thread.</summary>
public sealed class ChatAudioSession : IDisposable, IChatAudioSession
{
    private readonly IAudioSettingsRepository _settings;
    private readonly ILogger<ChatAudioSession> _logger;
    private readonly DispatcherTimer _timer;
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private Task? _initialization;
    private ChatAudioPlayback? _playback;
    private ChatPlaybackSource? _source;
    private ChatFileVM? _file;
    private CancellationTokenSource? _loading;
    private (string Coordinator, int FileId)? _key;
    private bool _disposed;
    private readonly ChatMediaPlayback? _global;
    private readonly AttenuationFollower _attenuation;

    public event Action? Changed;
    public double Volume { get; private set; } = 1;
    public bool IsLoading => _loading != null;
    public bool IsPlaying => _playback?.IsPlaying == true;
    public bool HasError { get; private set; }
    public double Position => _playback?.Position ?? 0;
    public double Duration => _playback?.Duration ?? 0;

    public ChatAudioSession(IAudioSettingsRepository settings, ILogger<ChatAudioSession> logger, ChatMediaPlayback? global = null,
        IAttenuationController? attenuation = null)
    {
        _global = global;
        _attenuation = new AttenuationFollower(attenuation, AttenuationTarget.Media,
            action => Dispatcher.UIThread.Post(action), ApplyAttenuation);
        _settings = settings;
        _logger = logger;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) => Refresh();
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
        try
        {
            var volume = await _settings.GetChatAudioVolumeAsync();
            Volume = double.IsFinite(volume) ? Math.Clamp(volume, 0, 1) : 1;
        }
        catch (Exception exception) { _logger.LogWarning(exception, "Could not load chat audio volume."); }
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

        // Serialize writes so an older slider release cannot overwrite a newer one.
        var savedVolume = Volume;
        await _saveLock.WaitAsync();
        try { await _settings.UpdateChatAudioVolumeAsync(savedVolume); }
        catch (Exception exception) { _logger.LogWarning(exception, "Could not save chat audio volume."); }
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
            _playback = source.Download is { } download
                ? new ChatAudioPlayback(download, source.FileName, PlaybackVolume)
                : new ChatAudioPlayback(source.Path!, PlaybackVolume);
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
            _playback?.Seek(position);
            Changed?.Invoke();
        }
        catch (Exception exception) { Fail(exception); }
    }

    private void Refresh()
    {
        try { _playback?.Update(); }
        catch (Exception exception) { Fail(exception); }
        Changed?.Invoke();
    }

    private void Fail(Exception exception)
    {
        _logger.LogWarning(exception, "Chat audio playback failed.");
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
        // After the player, which may still be reading from it
        _source?.Dispose();
        _source = null;
        _file = null;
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
        Stop();
    }
}
