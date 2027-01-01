using Client.Core.Settings;

namespace Client.Application.Settings;

/// <summary>The preferences of the overlay. They change on the settings page and in the overlay itself.</summary>
public interface IOverlaySettingsService
{
    /// <summary>The settings in effect, the defaults until <see cref="ApplyAsync"/>.</summary>
    OverlaySettings Current { get; }

    /// <summary>Raised on the thread of the change.</summary>
    event Action? SettingsChanged;

    /// <summary>Puts the saved settings into effect. Called once at start.</summary>
    Task ApplyAsync();

    /// <summary>Puts the settings into effect at once and saves them.</summary>
    Task SaveSettingsAsync(OverlaySettings settings);
}
