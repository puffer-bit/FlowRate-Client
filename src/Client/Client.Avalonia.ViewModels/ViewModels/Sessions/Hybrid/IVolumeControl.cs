namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// The sound of someone we hear: a peer in the list or the screen they show. One view adjusts both.
/// </summary>
public interface IVolumeControl
{
    double Volume { get; set; }
    double MaxVolume { get; }
    bool IsMuted { get; set; }

    /// <summary>The volume in percent, as the menu shows it.</summary>
    string VolumePercentText { get; }

    /// <summary>Louder than the original: the percent is drawn in the color of overdrive.</summary>
    bool IsAmplified { get; }

    void ToggleMute();
}
