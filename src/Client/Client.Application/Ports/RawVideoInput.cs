using System.ComponentModel;

namespace Client.Application.Ports;

/// <summary>How the pixels of a <see cref="RawVideoInput"/> are laid out.</summary>
public enum RawVideoFormat
{
    /// <summary>4 bytes a pixel: blue, green, red, then alpha, which is ignored.</summary>
    Bgra,

    /// <summary>4 bytes a pixel: red, green, blue, then alpha, which is ignored.</summary>
    Rgba,

    /// <summary>
    /// Planar YUV 4:2:0: the full Y plane, then the U and the V planes at half the width and the height. The width
    /// and the height are even.
    /// </summary>
    I420
}

/// <summary>
/// Pictures the host draws or decodes itself, shown as a screen or as a camera. Tightly packed: no padding at the
/// end of a row. The picture is sent <see cref="Framerate"/> times a second, paced by the clock: a host that is
/// late leaves the last picture on, one that is early replaces a picture nobody took yet.
/// </summary>
/// <remarks>
/// Scaled and encoded like any screen, to the height and the bitrate of the session. One input feeds one screen or
/// one camera; two take a <see cref="RawVideoInput"/> each. The picture written last stays: a screen started again
/// after a reconnect shows it at once.
/// </remarks>
public sealed record RawVideoInput : VideoInput
{
    private readonly Lock _lock = new();
    private byte[]? _next;
    private byte[]? _last;
    private TaskCompletionSource _taken = NewTaken();

    /// <param name="framerate">Pictures a second, from 1 to 144.</param>
    public RawVideoInput(int width, int height, int framerate = 30, RawVideoFormat format = RawVideoFormat.Bgra)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 2);

        if (framerate is < 1 or > 144)
            throw new ArgumentOutOfRangeException(nameof(framerate), framerate, "From 1 to 144");

        if (format == RawVideoFormat.I420 && (width % 2 != 0 || height % 2 != 0))
            throw new ArgumentException("I420 takes an even width and height", nameof(format));

        Width = width;
        Height = height;
        Framerate = framerate;
        Format = format;
        FrameSize = format == RawVideoFormat.I420 ? width * height * 3 / 2 : width * height * 4;
    }

    public int Width { get; }

    public int Height { get; }

    public int Framerate { get; }

    public RawVideoFormat Format { get; }

    /// <summary>The bytes of one picture.</summary>
    public int FrameSize { get; }

    /// <summary>
    /// Shows <paramref name="frame"/> from the next tick on, in place of a picture nobody took yet. Never waits:
    /// for a host that draws on its own clock.
    /// </summary>
    /// <exception cref="ArgumentException">The picture is not <see cref="FrameSize"/> bytes.</exception>
    public void WriteFrame(ReadOnlySpan<byte> frame)
    {
        CheckSize(frame.Length);

        lock (_lock)
            _next = frame.ToArray();
    }

    /// <summary>
    /// Shows <paramref name="frame"/> once the picture written before was taken: for a host that decodes faster
    /// than real time, held to <see cref="Framerate"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The picture is not <see cref="FrameSize"/> bytes.</exception>
    public async ValueTask WriteFrameAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default)
    {
        CheckSize(frame.Length);
        var copy = frame.ToArray();

        while (true)
        {
            Task taken;

            lock (_lock)
            {
                if (_next == null)
                {
                    _next = copy;
                    return;
                }

                taken = _taken.Task;
            }

            await taken.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Takes nothing more: what is shown goes black from the next tick on, until a picture is written.</summary>
    public void Clear()
    {
        TaskCompletionSource taken;

        lock (_lock)
        {
            _next = null;
            _last = null;
            taken = _taken;
            _taken = NewTaken();
        }

        taken.TrySetResult();
    }

    /// <summary>
    /// The picture to send now: the one written since the last tick, or the last one again. Called by the media
    /// engine that shows the input, every tick; not by the host.
    /// </summary>
    /// <returns>Null while nothing was written.</returns>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public byte[]? TakeFrame()
    {
        TaskCompletionSource? taken = null;
        byte[]? frame;

        lock (_lock)
        {
            if (_next != null)
            {
                _last = _next;
                _next = null;
                taken = _taken;
                _taken = NewTaken();
            }

            frame = _last;
        }

        taken?.TrySetResult();
        return frame;
    }

    private void CheckSize(int length)
    {
        if (length != FrameSize)
            throw new ArgumentException($"A picture of {Width}x{Height} {Format} takes {FrameSize} bytes, not {length}",
                "frame");
    }

    private static TaskCompletionSource NewTaken() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
