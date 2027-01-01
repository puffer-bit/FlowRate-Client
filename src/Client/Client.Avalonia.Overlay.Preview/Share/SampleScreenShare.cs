using System;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Client.Application.Ports;
using Client.Avalonia.Video;
using Client.Core.Media;
using Client.ViewModels.Sessions.Hybrid;
using ReactiveUI;

namespace Client.Avalonia.Overlay.Preview;

/// <summary>
/// Our share: starts with the dialog of the client and the real choice of the desktop, and goes no further than the
/// preview of the lab. UI thread.
/// </summary>
internal sealed class SampleScreenShare
{
    private readonly PipeWireSession _capture;
    private readonly SampleDrawing _drawing;
    private readonly SampleShareOptions _options = new();
    private ScreenShareSettings _settings = new();
    private PipeWireVideoInput? _input;
    private bool _isBusy;

    public SampleScreenShare(PipeWireSession capture, SampleDrawing drawing)
    {
        _capture = capture;
        _drawing = drawing;
        capture.Ended += message => End(message);
    }

    /// <summary>The view registered last answers: the main window, or the overlay while it is open.</summary>
    public Interaction<VideoSourceSelectWindowVM, ScreenShareRequest?> SelectSources { get; } = new();

    public bool IsOn => _input != null;

    public event Action<PipeWireVideoInput>? Started;

    /// <summary>Carries why it stopped, when that was not the user.</summary>
    public event Action<string?>? Stopped;

    public Task ToggleAsync() => IsOn ? StopAsync() : ChooseAsync();

    /// <summary>Asks what to share, or what to share instead.</summary>
    public async Task ChooseAsync()
    {
        if (_isBusy)
            return;

        _isBusy = true;
        try
        {
            var dialog = new VideoSourceSelectWindowVM(_options.Create(_settings, _capture.ScreenCast, _input, _drawing.IsAllowed));
            // The desktop closes the running capture before it asks again
            using var pick = dialog.WhenAnyValue(vm => vm.IsPicking).Where(isPicking => isPicking).Subscribe(_ => _capture.Pause());

            var request = await SelectSources.Handle(dialog);
            if (request?.Input is not PipeWireVideoInput input)
            {
                dialog.Abandon();
                if (dialog.IsSharedInputLost)
                    End(null);
                return;
            }

            _settings = request.Settings;
            _drawing.IsAllowed = request.CanViewersDraw ?? _drawing.IsAllowed;
            // Only the settings were changed, and the capture has none of them but the rate
            if (input == _input)
                return;

            _capture.Start(input, new PipeWireFeedOptions(_settings.Framerate,
                IsDmaBuf: VideoSurfaceSupport.Supports(VideoSurfaceKinds.DmaBuf), IsCaptureOnly: false, CopiesBuffers: false));
            _input = input;
            Started?.Invoke(input);
        }
        catch (Exception exception)
        {
            await _capture.StopAsync();
            End(exception.Message);
        }
        finally
        {
            _isBusy = false;
        }
    }

    public async Task StopAsync()
    {
        if (!IsOn)
            return;

        End(null);
        await _capture.StopAsync();
    }

    private void End(string? message)
    {
        _input = null;
        Stopped?.Invoke(message);
    }
}
