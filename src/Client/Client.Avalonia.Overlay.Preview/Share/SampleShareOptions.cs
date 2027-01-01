using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Client.Application.Ports;
using Client.Application.Ports.Repositories;
using Client.Core.Media;
using Client.ViewModels.Sessions.Hybrid;
using Shared.Enums;

namespace Client.Avalonia.Overlay.Preview;

/// <summary>What the dialog that starts a share is filled with here: only its choice of the screen is real.</summary>
internal sealed class SampleShareOptions
{
    private readonly DismissedPrompts _dismissedPrompts = new();
    private readonly AudioApps _audioApps = new();
    private readonly Capabilities _capabilities = new();

    public VideoSourceSelectOptions Create(ScreenShareSettings settings, IScreenCastClient screenCast, VideoInput? shared,
        bool canViewersDraw) =>
        VideoSourceSelectOptions.ForScreen(settings, _dismissedPrompts) with
        {
            ScreenCastClient = screenCast,
            AudioApps = _audioApps,
            CanShareAudio = true,
            SharedInput = shared,
            CanViewersDraw = canViewersDraw,
            MediaCapabilities = _capabilities,
            CanChooseCodec = true,
            // Somebody in the call has an old computer
            CountCannotDecode = codec => codec == VideoCodec.AV1 ? 1 : 0
        };

    private sealed class DismissedPrompts : IDismissedPromptsRepository
    {
        private readonly HashSet<string> _dismissed = [];

        public Task<bool> IsDismissedAsync(string promptKey) => Task.FromResult(_dismissed.Contains(promptKey));

        public Task SetAsync(string promptKey, bool isDismissed)
        {
            if (isDismissed)
                _dismissed.Add(promptKey);
            else
                _dismissed.Remove(promptKey);
            return Task.CompletedTask;
        }
    }

    private sealed class AudioApps : IAudioAppProvider, IDisposable
    {
        public IReadOnlyList<AudioApp> Apps { get; } =
            [new("firefox", "Firefox", [1]), new("overwatch", "Overwatch", [2]), new("spotify", "Spotify", [3])];

        // The list never changes
        public event Action? Changed { add { } remove { } }

        public IDisposable Watch() => this;

        public void Dispose() { }
    }

    private sealed class Capabilities : IMediaCapabilities
    {
        public bool HasHardwareScreenShareEncoder => true;
        public IReadOnlyList<string> ScreenShareDecoders => ["vah264dec"];
        public IReadOnlyList<string> ScreenShareAv1Decoders => ["dav1ddec"];
        public IReadOnlyList<string> ScreenShareEncoders => ["vah264enc"];
        public IReadOnlyList<string> ScreenShareAv1Encoders => ["vaav1enc"];
        public bool CanCaptureScreenAudio => true;
    }
}
