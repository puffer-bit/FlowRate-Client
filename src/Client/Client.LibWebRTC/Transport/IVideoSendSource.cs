using Client.Application.Ports;
using Client.Core.Media;

namespace Client.LibWebRTC.Transport;

/// <summary>
/// A screen we send whose pictures come encoded from the capture: libwebrtc packetizes, paces and
/// resends them, and asks the listener it was made with for the bitrate and the keyframes.
/// </summary>
public interface IVideoSendSource : IDisposable
{
    /// <summary>The next picture, in the codec of the section it is sent in. Any thread, one at a time.</summary>
    void Push(EncodedVideoFrame frame);

    /// <summary>
    /// What libwebrtc did with the pictures since the previous call, and starts the next window; null
    /// where the platform does not measure it. Any thread.
    /// </summary>
    VideoSendTiming? TakeTiming() => null;
}

/// <param name="Pushed">Pictures pushed into the source.</param>
/// <param name="Encoded">Pictures the encoder of the section took; the rest libwebrtc never sent on.</param>
/// <param name="Queue">From a push to the encoder taking the picture.</param>
public readonly record struct VideoSendTiming(long Pushed, long Encoded, TimingStats Queue);

/// <summary>
/// A picture the peer captures and encodes itself, as the camera of a phone: it is the capture and
/// the source of its section at once, so nothing is pushed into it and libwebrtc keeps the bitrate and
/// the keyframes to itself.
/// </summary>
public interface IPeerVideoCapture : IScreenCapture, IVideoSendSource
{
    /// <summary>
    /// Where the peer draws what it sends itself, as a browser plays its own capture, in place of
    /// <see cref="IScreenCapture.PreviewFrameReady"/>; null where the preview comes as frames.
    /// </summary>
    IVideoSurface? PreviewSurface => null;
}

/// <summary>
/// A sound the peer captures and sends itself, as the one a browser shares with a screen: it is the capture
/// and the source of its section at once, so no samples are pushed through it.
/// </summary>
public interface IPeerAudioCapture : IAudioCapture, IAudioSendSource
{
    /// <summary>Stops or resumes sending, as no samples pass through the muting of the transport.</summary>
    void SetMuted(bool isMuted);
}

/// <summary>What libwebrtc wants of the encoder of a screen we send. Called on a thread of libwebrtc.</summary>
public interface IVideoSendListener
{
    /// <summary>The bitrate the network takes now, in kbit/s.</summary>
    void OnBitrate(int kbps);

    /// <summary>The next picture should be a keyframe, as a viewer joined or lost one.</summary>
    void OnKeyFrameRequested();
}

/// <summary>
/// A sound we send that is not the microphone, as the sound of a shown screen: libwebrtc encodes what
/// is pushed into it, and nothing of the processing of the microphone touches it.
/// </summary>
public interface IAudioSendSource : IDisposable
{
    /// <summary>
    /// The next 10 ms, in 16-bit samples, interleaved when there are two channels. Any thread, one at
    /// a time. The samples are borrowed for this call; consume or copy them before returning.
    /// </summary>
    void Push(ReadOnlySpan<short> samples, int sampleRate, int channels);
}

/// <summary>A section we send in, and what goes into it.</summary>
/// <param name="Mid">The mid of the section, null for a new one the peer adds to its offer.</param>
/// <param name="Kind">audio or video, what a new section is.</param>
/// <param name="Video">The screen or camera of a video section; null in a video section of a paused screen,
/// which keeps its stream and sends nothing.</param>
/// <param name="Audio">The sound of an audio section, or null for the microphone.</param>
public sealed record SendSection(string? Mid, string Kind, IVideoSendSource? Video = null, IAudioSendSource? Audio = null);
