using Client.Core.Settings;

namespace Client.Application.Settings;

/// <summary>How the streams are received and lost packets are made up for.</summary>
public interface IMediaTransferService
{
    /// <summary>Puts the saved settings into effect. Called once at start, before a session is joined.</summary>
    Task ApplyAsync();

    /// <summary>
    /// Saves the settings and puts them into effect: the buffers at once, the resending of what we receive at the
    /// next join and the rest with the next stream.
    /// </summary>
    Task SaveSettingsAsync(MediaTransferSettings settings);
}
