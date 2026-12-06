namespace Client.Application.Ports;

/// <summary>
/// Sound the host writes itself: 16-bit samples at 48 kHz, mono or stereo interleaved. Sent as the voice, which
/// is mono, so stereo is mixed down as it goes out; or as the sound of a shown screen, which is stereo, so mono
/// is heard on both sides. The sound goes out in pieces of 10 ms paced by the clock: a gap in the writing goes
/// out as silence, and the sound after it follows on.
/// </summary>
/// <remarks>
/// Holds up to <see cref="BufferLength"/> of sound: <see cref="WriteAsync"/> waits for room, so a host that
/// decodes faster than real time is held to it. The sound keeps being taken while the microphone is muted, as
/// a radio keeps playing. One input feeds one voice or one screen; two take a <see cref="PcmAudioInput"/> each.
/// </remarks>
public sealed record PcmAudioInput : AudioInput
{
    public const int SampleRate = 48000;

    /// <summary>The samples of one channel in one piece of the sound, 10 ms.</summary>
    public const int FrameSamples = SampleRate / 100;

    private readonly PcmBuffer _buffer;

    /// <param name="channels">1, or 2 for interleaved stereo.</param>
    /// <param name="bufferLength">How much sound is held ahead; 200 ms by default, at least 20 ms.</param>
    public PcmAudioInput(int channels = 1, TimeSpan? bufferLength = null)
    {
        if (channels is not (1 or 2))
            throw new ArgumentOutOfRangeException(nameof(channels), channels, "Mono or stereo");

        var length = bufferLength ?? TimeSpan.FromMilliseconds(200);
        if (length < TimeSpan.FromMilliseconds(20))
            throw new ArgumentOutOfRangeException(nameof(bufferLength), length, "At least 20 ms");

        Channels = channels;
        BufferLength = length;
        _buffer = new PcmBuffer((int)(length.TotalSeconds * SampleRate), channels);
    }

    public int Channels { get; }

    public TimeSpan BufferLength { get; }

    /// <summary>The sound written and not sent yet.</summary>
    public TimeSpan Buffered => TimeSpan.FromSeconds((double)_buffer.Count / SampleRate);

    /// <summary>
    /// The sound ran out: everything written went out, and silence follows. Raised once per gap, on the thread
    /// that paces the voice; a handler must not block. The end of a track, for a host that writes them one by one.
    /// </summary>
    public event Action? Drained
    {
        add => _buffer.Drained += value;
        remove => _buffer.Drained -= value;
    }

    /// <summary>
    /// Writes <paramref name="samples"/>, waiting for room as long as the buffer is full. With stereo, the count
    /// must be even.
    /// </summary>
    public async ValueTask WriteAsync(ReadOnlyMemory<short> samples, CancellationToken cancellationToken = default)
    {
        CheckWhole(samples.Length);

        while (!samples.IsEmpty)
        {
            var written = _buffer.Write(samples.Span, out var room);
            samples = samples[(written * Channels)..];

            if (!samples.IsEmpty)
                await room.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Writes what fits at once, without waiting.</summary>
    /// <returns>The samples written, of <paramref name="samples"/>: whole frames, fewer when the buffer filled up.</returns>
    public int Write(ReadOnlySpan<short> samples)
    {
        CheckWhole(samples.Length);
        return _buffer.Write(samples, out _) * Channels;
    }

    /// <summary>Drops the sound written and not sent yet: what is written next goes out at once.</summary>
    public void Clear() => _buffer.Clear();

    /// <summary>
    /// Fills <paramref name="frame"/> with the next samples in <paramref name="channels"/>, mixed down or spread
    /// out as needed, and the rest with silence. Called by the voice or the screen that sends the input, every 10 ms.
    /// </summary>
    /// <returns>Whether there was any sound.</returns>
    internal bool Read(Span<short> frame, int channels = 1) => _buffer.Read(frame, channels);

    private void CheckWhole(int length)
    {
        if (Channels == 2 && length % 2 != 0)
            throw new ArgumentException("Stereo takes whole frames: an even count of samples", "samples");
    }

    /// <summary>The frames between the writer and the sender, in a ring, as many channels as written.</summary>
    private sealed class PcmBuffer(int capacity, int channels)
    {
        private readonly short[] _ring = new short[capacity * channels];
        private readonly Lock _lock = new();

        // In frames: one sample of every channel
        private int _start;
        private int _count;
        private bool _hadSound;
        private TaskCompletionSource _room = NewRoom();

        public event Action? Drained;

        public int Count
        {
            get
            {
                lock (_lock)
                    return _count;
            }
        }

        /// <returns>The frames taken; <paramref name="room"/> completes once there is room again.</returns>
        public int Write(ReadOnlySpan<short> samples, out Task room)
        {
            lock (_lock)
            {
                var frames = Math.Min(samples.Length / channels, capacity - _count);
                var end = (_start + _count) % capacity;
                var first = Math.Min(frames, capacity - end);

                samples[..(first * channels)].CopyTo(_ring.AsSpan(end * channels));
                samples[(first * channels)..(frames * channels)].CopyTo(_ring);

                _count += frames;
                _hadSound |= frames > 0;

                if (_count == capacity && _room.Task.IsCompleted)
                    _room = NewRoom();

                room = _room.Task;
                return frames;
            }
        }

        public bool Read(Span<short> frame, int outChannels)
        {
            var wanted = frame.Length / outChannels;
            int taken;
            bool isDrained;
            TaskCompletionSource room;

            lock (_lock)
            {
                taken = Math.Min(wanted, _count);

                for (var index = 0; index < taken; index++)
                {
                    var at = (_start + index) % capacity * channels;

                    if (channels == outChannels)
                        _ring.AsSpan(at, channels).CopyTo(frame[(index * outChannels)..]);
                    else if (outChannels == 1)
                        frame[index] = (short)((_ring[at] + _ring[at + 1]) / 2);
                    else
                        frame[index * 2] = frame[index * 2 + 1] = _ring[at];
                }

                _start = (_start + taken) % capacity;
                _count -= taken;

                // Once per gap: the next one needs sound written first
                isDrained = _hadSound && _count == 0;
                _hadSound &= !isDrained;
                room = _room;
            }

            frame[(taken * outChannels)..].Clear();

            if (taken > 0)
                room.TrySetResult();

            if (isDrained)
                Drained?.Invoke();

            return taken > 0;
        }

        public void Clear()
        {
            TaskCompletionSource room;

            lock (_lock)
            {
                _start = 0;
                _count = 0;
                _hadSound = false;
                room = _room;
            }

            room.TrySetResult();
        }

        private static TaskCompletionSource NewRoom() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
