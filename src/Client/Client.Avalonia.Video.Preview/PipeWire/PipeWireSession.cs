using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Application.Ports;
using Client.Core.Media;
using Client.GStreamer.Loader;
using Client.Services.ScreenCast.Linux;
using Microsoft.Extensions.Logging;

namespace Client.Avalonia.Video.Preview;

/// <summary>
/// The desktop dialog that picks a source, and the capture of what was picked. Used from the UI thread, where its
/// events come too.
/// </summary>
internal sealed class PipeWireSession : IDisposable
{
    private readonly Action<RawVideoFrame> _onFrame;
    private readonly ILogger _logger;
    private XdgDesktopPortalClient? _portal;
    private PipeWireVideoInput? _input;
    private PipeWireFeed? _feed;

    // Tells the callbacks of the running capture from late ones of a stopped capture
    private int _version;
    private bool _isDisposed;

    public PipeWireSession(Action<RawVideoFrame> onFrame, ILogger logger)
    {
        _onFrame = onFrame;
        _logger = logger;
    }

    public bool IsCapturing => _feed != null;

    public event Action<PipeWireRates>? RatesChanged;

    /// <summary>The capture ended by itself: the desktop stopped it or it failed. Carries the words for the user.</summary>
    public event Action<string>? Ended;

    /// <summary>Asks for a screen or a window in the dialog of the desktop; null when it was cancelled.</summary>
    public async Task<PipeWireVideoInput?> SelectAsync(CancellationToken cancellationToken)
    {
        if (!GStreamerRuntime.Load(_logger))
            throw new InvalidOperationException(GStreamerRuntime.Failure);

        _portal ??= CreatePortal();

        if (await _portal.SelectSourceAsync(cancellationToken) is not PipeWireVideoInput input)
            return null;

        if (!_isDisposed)
            return input;

        input.Remote.Dispose();
        return null;
    }

    /// <summary>Starts the capture and takes over the input, also when it fails to start.</summary>
    public void Start(PipeWireVideoInput input, PipeWireFeedOptions options)
    {
        StopFeed();
        _input = input;
        var version = _version;

        try
        {
            _feed = new PipeWireFeed(input, options, _onFrame,
                rates => Dispatcher.UIThread.Post(() =>
                {
                    if (version == _version)
                        RatesChanged?.Invoke(rates);
                }),
                error =>
                {
                    _logger.LogError(error, "PipeWire capture failed");
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (version == _version)
                            _ = EndAsync(error.Message);
                    });
                }, _logger);
        }
        catch
        {
            StopFeed();
            throw;
        }
    }

    public async Task StopAsync()
    {
        StopFeed();

        if (_portal != null && !_isDisposed)
            await _portal.CloseAsync();
    }

    public void Dispose()
    {
        _isDisposed = true;
        StopFeed();
        _portal?.Dispose();
    }

    private XdgDesktopPortalClient CreatePortal()
    {
        var portal = new XdgDesktopPortalClient(new ConsoleLogger<XdgDesktopPortalClient>());
        portal.Closed += () => Dispatcher.UIThread.Post(() =>
        {
            if (!IsCapturing)
                return;

            StopFeed();
            Ended?.Invoke("Sharing stopped by the desktop.");
        });
        return portal;
    }

    private async Task EndAsync(string message)
    {
        try
        {
            await StopAsync();
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Failed to close the portal session");
        }

        if (!_isDisposed)
            Ended?.Invoke(message);
    }

    private void StopFeed()
    {
        _version++;
        _feed?.Dispose();
        _feed = null;
        _input?.Remote.Dispose();
        _input = null;
    }
}
