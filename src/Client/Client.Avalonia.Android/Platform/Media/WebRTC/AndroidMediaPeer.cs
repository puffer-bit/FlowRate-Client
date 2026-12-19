using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Client.Application.Ports;
using Client.Core.Media;
using Client.Core.Settings;
using Client.LibWebRTC.Native;
using Client.LibWebRTC.Transport;
using Com.Flowrate.Rtc;
using Shared.Enums.WebRTC;

namespace Client.Droid.Platform.Media.WebRTC;

/// <summary>
/// The media peer of Android, over MediaPeer.java. The system chooses the microphone and processes
/// it, with the echo canceller and the noise suppressor of the device, so the settings of the
/// microphone are kept as they are. The sound is routed as for a call while the peer lives.
/// Screens are decoded here, by MediaCodec where the device can, and handed out as I420 pictures.
/// </summary>
internal sealed class AndroidMediaPeer : IMediaPeer
{
    private readonly MediaPeer _peer;
    private readonly bool _isMicrophoneAllowed;

    /// <param name="isMicrophoneAllowed">False without the permission to record: the peer only
    /// listens and its microphone stays off.</param>
    public AndroidMediaPeer(IMediaPeerListener listener, bool isMicrophoneAllowed)
    {
        _isMicrophoneAllowed = isMicrophoneAllowed;
        MediaPeer.Initialize(global::Android.App.Application.Context);
        _peer = new MediaPeer(new PeerListener(listener));
        if (!isMicrophoneAllowed)
            _peer.SetMicrophoneEnabled(false);
        AndroidCallAudioRouter.Instance.BeginCall();
    }

    // The microphone and the camera: no screen is sent from here. The Java side takes null items, a section
    // without a mid or a camera, which its binding does not say
    public void Negotiate(string offer, IReadOnlyList<SendSection> sends) =>
        _peer.Negotiate(offer, sends.Select(send => send.Mid!).ToArray(),
            sends.Select(send => (send.Video as AndroidCameraCapture)?.Java!).ToArray());

    public void Offer(IReadOnlyList<SendSection> sends) =>
        _peer.Offer(sends.Select(send => send.Mid!).ToArray(), sends.Select(send => send.Kind == "video").ToArray(),
            sends.Select(send => (send.Video as AndroidCameraCapture)?.Java!).ToArray());

    public void Answer(string answer) => _peer.Answer(answer);

    public IPeerVideoCapture? CreateVideoCapture(VideoInput input, ScreenShareSettings settings, VideoCodec codec) =>
        AndroidCameraCapture.Create(input, settings);

    public void SetMicrophoneEnabled(bool isEnabled) => _peer.SetMicrophoneEnabled(isEnabled && _isMicrophoneAllowed);

    public bool SetMicrophone(AudioInput input, NoiseSuppressionLevel noiseSuppression, bool isEchoCancellationEnabled,
        bool isAutoGainControlEnabled) => true;

    public void SetMicrophoneVolume(double volume)
    {
    }

    public void SetVoiceGate(VoiceGateOptions? voiceGate)
    {
    }

    public void SetVolume(string mid, double volume) => _peer.SetVolume(mid, volume);

    public void RequestStats(bool isDetailed) => _peer.RequestStats(isDetailed);

    public void Dispose()
    {
        try
        {
            _peer.Close();
        }
        finally
        {
            _peer.Dispose();
            AndroidCallAudioRouter.Instance.EndCall();
        }
    }

    private sealed class PeerListener(IMediaPeerListener listener) : Java.Lang.Object, MediaPeer.IListener
    {
        public void OnConnectionChanged(string? state) => listener.OnConnectionChanged(state switch
        {
            "NEW" => WebRTCConnectionState.New,
            "CONNECTING" => WebRTCConnectionState.Connecting,
            "CONNECTED" => WebRTCConnectionState.Connected,
            "DISCONNECTED" => WebRTCConnectionState.Disconnected,
            "FAILED" => WebRTCConnectionState.Failed,
            _ => WebRTCConnectionState.Closed
        });

        public void OnNegotiated(string? localSdp) => listener.OnNegotiated(localSdp ?? string.Empty);

        public void OnOffered(string? localSdp) => listener.OnOffered(localSdp ?? string.Empty);

        public void OnFailed(string? error) => listener.OnFailed(error ?? "unknown");

        /// <summary>"mid=level;...;local=level" and the whole reading, see MediaPeer.Listener.onStats.</summary>
        public void OnStats(string? levels, string? report)
        {
            var parsed = new List<VoiceLevel>();

            foreach (var item in (levels ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = item.Split('=', 2);

                if (parts.Length == 2 && double.TryParse(parts[1], CultureInfo.InvariantCulture, out var level))
                    parsed.Add(new VoiceLevel(parts[0] == "local" ? null : parts[0], level));
            }

            // The levels of the reading are the ones above: the report has them after the volume
            listener.OnStats(report == null ? new TransportStats(parsed) : StatsReader.Read(report) with { Levels = parsed });
        }

        // On the decoding thread of the stream, where an exception would reach libwebrtc
        public void OnPicture(string? mid, MediaPeer.Picture? picture)
        {
            if (picture == null)
                return;

            AndroidPictureFrame frame;

            try
            {
                frame = AndroidPictureFrame.Wrap(picture);
            }
            catch (Exception)
            {
                return;
            }

            try
            {
                if (mid != null)
                    listener.OnVideoFrame(mid, new RawVideoFrame(IntPtr.Zero, frame.Width, frame.Height, 0)
                    {
                        Timestamp = picture.TimestampNs,
                        Gpu = frame
                    });
            }
            catch (Exception)
            {
                // The picture is dropped
            }
            finally
            {
                // A view that keeps the picture took a reference of its own
                frame.Dispose();
            }
        }
    }
}
