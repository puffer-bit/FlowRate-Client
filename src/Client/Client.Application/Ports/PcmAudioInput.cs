namespace Client.Application.Ports;

/// <summary>
/// Sound the host writes itself, sent as the voice: 16-bit samples at 48 kHz, mono or stereo interleaved.
/// The voice is mono, so stereo is mixed down as it is written. The sound goes out in pieces of 10 ms paced by
/// the clock: a gap in the writing goes out as silence, and the sound after it follows on.
/// </summary>
/// <remarks>
/// Holds up to <see cref="BufferLength"/> of sound: <see cref="WriteAsync"/> waits for room, so a host that
/// decodes faster than real time is held to it. The sound keeps being taken while the microphone is muted, as
/// a radio keeps playing. One input feeds one voice; two sessions take a <see cref="PcmAudioInput"/> each.
/// </remarks>
public sealed record PcmAudioInput : AudioInput
{
    public const int SampleRate = 48000;

    /// <summary>The samples of one piece of the voice, 10 ms.</summary>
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
        _buffer = new PcmBuffer((int)(length.TotalSeconds * SampleRate));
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
            var written = _buffer.Write(samples.Span, Channels, out var room);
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
        return _buffer.Write(samples, Channels, out _) * Channels;
    }

    /// <summary>Drops the sound written and not sent yet: what is written next goes out at once.</summary>
    public void Clear() => _buffer.Clear();

    /// <summary>
    /// Fills <paramref name="frame"/> with the next mono samples, and the rest with silence. Called by the voice
    /// that sends the input, every 10 ms.
    /// </summary>
    /// <returns>Whether there was any sound.</returns>
    internal bool Read(Span<short> frame) => _buffer.Read(frame);

    private void CheckWhole(int length)
    {
        if (Channels == 2 && length % 2 != 0)
            throw new ArgumentException("Stereo takes whole frames: an even count of samples", "samples");
    }

    /// <summary>The mono samples between the writer and the voice, in a ring.</summary>
    private sealed class PcmBuffer(int capacity)
    {
        private readonly short[] _ring = new short[capacity];
        private readonly Lock _lock = new();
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
        public int Write(ReadOnlySpan<short> samples, int channels, out Task room)
        {
            lock (_lock)
            {
                var frames = Math.Min(samples.Length / channels, _ring.Length - _count);
                var end = (_start + _count) % _ring.Length;

                for (var frame = 0; frame < frames; frame++)
                {
                    _ring[end] = channels == 1
                        ? samples[frame]
                        : (short)((samples[frame * 2] + samples[frame * 2 + 1]) / 2);
                    end = end + 1 == _ring.Length ? 0 : end + 1;
                }

                _count += frames;
                _hadSound |= frames > 0;

                if (_count == _ring.Length && _room.Task.IsCompleted)
                    _room = NewRoom();

                room = _room.Task;
                return frames;
            }
        }

        public bool Read(Span<short> frame)
        {
            int taken;
            bool isDrained;
            TaskCompletionSource room;

            lock (_lock)
            {
                taken = Math.Min(frame.Length, _count);
                var first = Math.Min(taken, _ring.Length - _start);
                _ring.AsSpan(_start, first).CopyTo(frame);
                _ring.AsSpan(0, taken - first).CopyTo(frame[first..]);
                _start = (_start + taken) % _ring.Length;
                _count -= taken;

                // Once per gap: the next one needs sound written first
                isDrained = _hadSound && _count == 0;
                _hadSound &= !isDrained;
                room = _room;
            }

            frame[taken..].Clear();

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
