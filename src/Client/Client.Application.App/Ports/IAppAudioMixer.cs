namespace Client.Application.Ports;

/// <summary>A stream that another application, or the system, plays now.</summary>
/// <param name="Id">Stable while the stream lives, and unique among the streams of the platform.</param>
/// <param name="ProcessName">The name of the process, without a path; empty when unknown.</param>
/// <param name="Volume">The linear volume of the stream, from 0 to 1.</param>
public readonly record struct AppAudioStream(string Id, string ProcessName, double Volume);

/// <summary>
/// The volume of what the other applications and the system play, where the platform lets it be changed. The
/// streams of this application are never listed. Called on one thread at a time.
/// </summary>
public interface IAppAudioMixer : IDisposable
{
    IReadOnlyList<AppAudioStream> GetStreams();

    /// <summary>The volume of a stream now; null once it is gone or cannot be read.</summary>
    double? GetVolume(string streamId);

    /// <returns>False when the stream is gone or the volume could not be set.</returns>
    bool SetVolume(string streamId, double volume);
}
