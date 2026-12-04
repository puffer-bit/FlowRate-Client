using System.Collections.Generic;
using Client.Application.Ports;
using Client.Application.Sounds;

namespace Client.Browser.Platform.Audio;

/// <summary>
/// Plays the interface sounds through the audio context of the page, so they go to the output device the
/// voices go to. Each clip becomes one buffer of audio.js on its first play.
/// </summary>
internal sealed class BrowserSoundPlayer : ISoundPlayer
{
    // By reference: a clip is one instance for every play
    private readonly Dictionary<SoundClip, int> _ids = new(ReferenceEqualityComparer.Instance);
    private int _nextId;

    public void Play(SoundClip clip, float volume)
    {
        if (!_ids.TryGetValue(clip, out var id))
        {
            id = ++_nextId;
            _ids.Add(clip, id);
            BrowserAudio.LoadSound(id, clip.Pcm, clip.Channels, clip.SampleRate);
        }

        BrowserAudio.PlaySound(id, volume);
    }

    public void Stop(SoundClip clip)
    {
        if (_ids.TryGetValue(clip, out var id))
            BrowserAudio.StopSound(id);
    }

    public void Release(SoundClip clip)
    {
        if (_ids.Remove(clip, out var id))
            BrowserAudio.ReleaseSound(id);
    }
}
