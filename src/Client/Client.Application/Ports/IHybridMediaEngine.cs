namespace Client.Application.Ports;

/// <summary>
/// The media engine of the hybrid sessions of a host: the sound devices, and the capture, encoding and decoding of
/// pictures. Registered by <c>AddGStreamerMedia</c>; a host with an engine of its own registers its own. Without one
/// a host still talks and listens in PCM (<see cref="PcmAudioInput"/>), sends pictures it encodes itself
/// (<see cref="EncodedVideoInput"/>) and receives them encoded.
/// </summary>
public interface IHybridMediaEngine
{
    /// <summary>Loads the engine, at the first join. Called once.</summary>
    /// <returns>Null once it is loaded, or why it cannot be.</returns>
    string? Load();

    /// <summary>
    /// Plays the voices, or, without <paramref name="playsAudio"/>, mixes and drops them at the pace of a device;
    /// captures a microphone that is not a <see cref="PcmAudioInput"/>. Disposed with the services when it is
    /// <see cref="IDisposable"/>.
    /// </summary>
    IVoiceAudioDevice CreateVoiceDevice(bool playsAudio);

    /// <summary>Captures and encodes the screens and cameras we send, decodes the ones we watch; null for neither.</summary>
    IVideoMedia? Video { get; }

    /// <summary>Captures the sound of a screen that is not a <see cref="PcmAudioInput"/>; null for none.</summary>
    IAudioMedia? Audio { get; }
}
