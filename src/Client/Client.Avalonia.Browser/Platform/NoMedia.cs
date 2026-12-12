using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Client.Application.Ports;
using Client.Application.Sounds;
using Client.Core.Media;
using Client.Core.Settings;
using Client.Services;
using Client.ViewModels.Sessions.Chat;

namespace Client.Browser.Platform;

// What the desktop gets from Client.GStreamer and Client.OpenAL. The browser has neither: its voice goes
// through Media/ (the peer connection of the browser), its devices, microphone test and interface sounds
// through Audio/, and screens, cameras and the media of chats are off

internal sealed class NoMediaRuntimeLoader : IMediaRuntimeLoader
{
    public bool Load() => true;
    public bool UsesBundledRuntime => true;
}

internal sealed class NoMediaCapabilities : IMediaCapabilities
{
    public bool HasHardwareScreenShareEncoder => false;
    public IReadOnlyList<string> ScreenShareDecoders => [];
    public IReadOnlyList<string> ScreenShareAv1Decoders => [];
    public IReadOnlyList<string> ScreenShareEncoders => [];
    public IReadOnlyList<string> ScreenShareAv1Encoders => [];
    public bool CanCaptureScreenAudio => false;

    // No pictures are shown in the browser, so none are asked for
    public VideoWatchBlock GetWatchBlock(VideoCodec codec, Shared.Models.Media.H264Profile profile, VideoSettings settings) =>
        VideoWatchBlock.NoDecoder;
}

internal sealed class SilentAudioPlayerService : IAudioPlayerService
{
    public void Init() { }
    public void AddChannel(string id) { }
    public void RemoveChannel(string id) { }
    public void PlayPcm(byte[] pcmData) { }
    public void PlayPcm(string id, byte[] pcmData) { }
    public void ChangeVolume(float newVolume) { }
    public void ChangeVolume(string id, float newVolume) { }
    public void Stop() { }
    public void Dispose() { }
}

/// <summary>Plays no audio or video attachments: <see cref="ChatMediaPlayback"/> refuses them with the media off.</summary>
internal sealed class NoChatMediaSession : IChatAudioSession, IChatVideoSession
{
    public event Action? Changed { add { } remove { } }
    public event Action<RawVideoFrame>? FrameReady { add { } remove { } }
    public double Volume => 1;
    public bool IsLoading => false;
    public bool IsPlaying => false;
    public bool HasError => false;
    public double Position => 0;
    public double Duration => 0;
    public bool IsBuffering => false;
    public double? StreamProgress => null;
    public Task ToggleAsync(ChatFileVM file) => Task.CompletedTask;
    public Task SetVolumeAsync(double volume) => Task.CompletedTask;
    public void Seek(ChatFileVM file, double position) { }
    public void Stop() { }
    public bool IsCurrent(ChatFileVM? file) => false;
    public Task InitializeAsync() => Task.CompletedTask;
    public void RedisplayFrame() { }
}

/// <summary>The browser says nothing of the network to .NET: always online, connections find out themselves.</summary>
internal sealed class BrowserConnectivityMonitor : IConnectivityMonitor
{
    public bool IsNetworkAvailable => true;
    public event Action<bool>? Changed { add { } remove { } }
}
