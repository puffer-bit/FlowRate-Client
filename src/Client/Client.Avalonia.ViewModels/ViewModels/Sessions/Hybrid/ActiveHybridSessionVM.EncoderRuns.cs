using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Client.Application.Ports.Repositories;
using Client.Core.Media;
using Shared.Models.Media;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>How the encoder copes with our screen, kept for the advice of the next share.</summary>
public partial class ActiveHybridSessionVM
{
    private readonly IEncoderRunsRepository? _encoderRuns;

    // UI thread only
    private EncoderRunMeter? _encoderRunMeter;
    private ScreenShareSettings? _measuredSettings;

    private void MeasureEncoder(MediaPerfReport report)
    {
        if (_encoderRuns == null || _screenSettings is not { } settings ||
            report.Streams.FirstOrDefault(stream => stream is { IsOwn: true, SourceType: MediaSourceType.Screen })?.Encoder
                is not { } encoder)
            return;

        // The running share was changed: what was measured belongs to its former settings
        if (!ReferenceEquals(_measuredSettings, settings))
        {
            _ = SaveEncoderRunAsync();
            _measuredSettings = settings;
            _encoderRunMeter = new EncoderRunMeter(EncoderRun.HeightOf(settings), settings.Framerate);
        }

        _encoderRunMeter?.Add(encoder, report.Window);
    }

    private void FinishEncoderRun()
    {
        _ = SaveEncoderRunAsync();
        _encoderRunMeter = null;
        _measuredSettings = null;
    }

    private async Task SaveEncoderRunAsync()
    {
        if (_encoderRuns == null || _encoderRunMeter?.Run is not { } run)
            return;

        try
        {
            await _encoderRuns.SaveAsync(run);
        }
        catch (Exception)
        {
            // Only the advice goes without it
        }
    }

    /// <summary>The runs so far, with the one of the running share.</summary>
    private async Task<IReadOnlyList<EncoderRun>> GetEncoderRunsAsync()
    {
        if (_encoderRuns == null)
            return [];

        await SaveEncoderRunAsync();

        try
        {
            return await _encoderRuns.GetAsync();
        }
        catch (Exception)
        {
            return [];
        }
    }
}
