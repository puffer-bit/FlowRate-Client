namespace Client.Application.Ports;

/// <summary>
/// 10 ms of the voice of a user as it arrives, before its playback volume: 16-bit samples at
/// <paramref name="sampleRate"/>, <paramref name="channels"/> interleaved. Only valid during the call.
/// </summary>
public delegate void ReceivedAudioHandler(int userId, ReadOnlySpan<short> samples, int sampleRate, int channels);
