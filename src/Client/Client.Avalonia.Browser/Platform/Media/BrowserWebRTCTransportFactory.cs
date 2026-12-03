using Client.Application.Ports;
using Client.LibWebRTC.Transport;
using Microsoft.Extensions.Logging;

namespace Client.Browser.Platform.Media;

/// <summary>
/// The transports of the browser: the transport every platform shares, over <see cref="BrowserMediaPeer"/>.
/// Voice only: without video media no screen is watched, and the browser has none to show.
/// </summary>
internal sealed class BrowserWebRTCTransportFactory(ILoggerFactory loggerFactory) : IWebRTCTransportFactory
{
    public IWebRTCTransport Create(int sessionId, bool isPlaybackEnabled = true)
    {
        var peerLogger = loggerFactory.CreateLogger<BrowserMediaPeer>();

        return new LibWebRTCTransport(sessionId,
            listener => new MediaPeerWorker(peerListener => new BrowserMediaPeer(peerListener, peerLogger), listener),
            loggerFactory.CreateLogger<LibWebRTCTransport>(), isPlaybackEnabled);
    }
}

/// <summary>The peer connection is the browser's own: there is nothing to load.</summary>
internal sealed class BrowserLibWebRTCLoader : ILibWebRTCLoader
{
    public string? Load() => null;
}
