using System.Buffers.Binary;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace Client.TestBot;

/// <summary>
/// Writes the voice of each user into a WAV file of its own, user&lt;id&gt;.wav in <see cref="Folder"/>, as it
/// arrives through HybridSessionConnection.AudioReceived. The audio thread only queues a copy: the files are
/// written by a task of their own.
/// </summary>
internal sealed partial class VoiceRecorder : IAsyncDisposable
{
    private const int HeaderLength = 44;

    private readonly Channel<(int UserId, short[] Samples, int SampleRate, int Channels)> _queue =
        Channel.CreateUnbounded<(int, short[], int, int)>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Dictionary<int, FileStream> _files = [];
    private readonly ILogger<VoiceRecorder> _logger;
    private readonly Task _writing;

    public VoiceRecorder(string folder, ILogger<VoiceRecorder> logger)
    {
        Folder = Path.GetFullPath(folder);
        Directory.CreateDirectory(Folder);
        _logger = logger;
        _writing = Task.Run(WriteAsync);
    }

    public string Folder { get; }

    /// <summary>Queues 10 ms of a voice; on the audio thread, which must not wait.</summary>
    public void Write(int userId, ReadOnlySpan<short> samples, int sampleRate, int channels) =>
        _queue.Writer.TryWrite((userId, samples.ToArray(), sampleRate, channels));

    private async Task WriteAsync()
    {
        var bytes = Array.Empty<byte>();

        await foreach (var (userId, samples, sampleRate, channels) in _queue.Reader.ReadAllAsync())
        {
            try
            {
                if (!_files.TryGetValue(userId, out var file))
                {
                    file = new FileStream(Path.Combine(Folder, $"user{userId}.wav"), FileMode.Create, FileAccess.ReadWrite);
                    file.Write(Header(sampleRate, channels, 0));
                    _files[userId] = file;
                    LogStarted(userId, file.Name);
                }

                if (bytes.Length < samples.Length * 2)
                    bytes = new byte[samples.Length * 2];

                for (var index = 0; index < samples.Length; index++)
                    BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(index * 2), samples[index]);

                await file.WriteAsync(bytes.AsMemory(0, samples.Length * 2));
            }
            catch (IOException exception)
            {
                LogWriteFailed(exception, userId);
            }
        }
    }

    /// <summary>The header of a 16-bit PCM WAV file with <paramref name="dataLength"/> bytes of samples.</summary>
    private static byte[] Header(int sampleRate, int channels, int dataLength)
    {
        var header = new byte[HeaderLength];
        var span = header.AsSpan();
        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], 36 + dataLength);
        "WAVEfmt "u8.CopyTo(span[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], sampleRate * channels * 2);
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], (short)(channels * 2));
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], 16);
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], dataLength);
        return header;
    }

    /// <summary>Writes what is queued, and the lengths into the headers.</summary>
    public async ValueTask DisposeAsync()
    {
        _queue.Writer.TryComplete();
        await _writing;

        foreach (var file in _files.Values)
        {
            var dataLength = (int)Math.Min(int.MaxValue - 36, file.Length - HeaderLength);
            var header = new byte[8];
            BinaryPrimitives.WriteInt32LittleEndian(header, 36 + dataLength);
            file.Seek(4, SeekOrigin.Begin);
            await file.WriteAsync(header.AsMemory(0, 4));
            BinaryPrimitives.WriteInt32LittleEndian(header, dataLength);
            file.Seek(40, SeekOrigin.Begin);
            await file.WriteAsync(header.AsMemory(0, 4));
            await file.DisposeAsync();
        }

        _files.Clear();
    }

    [LoggerMessage(LogLevel.Information, "Recording the voice of user {UserId} into {Path}")]
    private partial void LogStarted(int userId, string path);

    [LoggerMessage(LogLevel.Warning, "Writing the voice of user {UserId} failed")]
    private partial void LogWriteFailed(Exception exception, int userId);
}
