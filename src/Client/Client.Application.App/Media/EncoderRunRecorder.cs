using Client.Application.Ports.Repositories;
using Client.Core.Media;
using Shared.Models.Media;

namespace Client.Application.Media;

/// <summary>
/// Measures how the encoder copes with our screen over a share and keeps it, for the codec advice of the next share.
/// </summary>
/// <remarks>Not thread-safe: used from the UI thread.</remarks>
public sealed class EncoderRunRecorder(IEncoderRunsRepository repository)
{
    private EncoderRunMeter? _meter;
    private ScreenShareSettings? _measuredSettings;

    /// <summary>Adds a window of the running share, sent with <paramref name="settings"/>.</summary>
    public void Add(MediaPerfReport report, ScreenShareSettings settings)
    {
        if (report.Streams.FirstOrDefault(stream => stream is { IsOwn: true, SourceType: MediaSourceType.Screen })?.Encoder
            is not { } encoder)
            return;

        // The running share was changed: what was measured belongs to its former settings
        if (!ReferenceEquals(_measuredSettings, settings))
        {
            _ = SaveAsync();
            _measuredSettings = settings;
            _meter = new EncoderRunMeter(EncoderRun.HeightOf(settings), settings.Framerate);
        }

        _meter?.Add(encoder, report.Window);
    }

    /// <summary>The share is over: what was measured is kept, the next share starts anew.</summary>
    public void Finish()
    {
        _ = SaveAsync();
        _meter = null;
        _measuredSettings = null;
    }

    /// <summary>The runs so far, with the one of the running share.</summary>
    public async Task<IReadOnlyList<EncoderRun>> GetRunsAsync()
    {
        await SaveAsync();

        try
        {
            return await repository.GetAsync();
        }
        catch (Exception)
        {
            return [];
        }
    }

    private async Task SaveAsync()
    {
        if (_meter?.Run is not { } run)
            return;

        try
        {
            await repository.SaveAsync(run);
        }
        catch (Exception)
        {
            // Only the advice goes without it
        }
    }
}
