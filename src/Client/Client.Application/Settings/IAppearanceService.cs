using Client.Core.Settings;

namespace Client.Application.Settings;

/// <summary>
/// The appearance settings as one snapshot: read once, changed as a whole, every change announced by
/// <see cref="Changed"/>. Whoever shows a setting applies it from that event, not from the page that changed it.
/// </summary>
public interface IAppearanceService
{
    /// <summary>
    /// The settings in effect; the defaults until <see cref="GetAsync"/> has read the saved ones.
    /// </summary>
    AppearanceSettings Current { get; }

    /// <returns>The settings, read from the storage the first time.</returns>
    Task<AppearanceSettings> GetAsync();

    /// <summary>
    /// Changes the settings: <see cref="Changed"/> is raised at once, the storage is written after. Changes that come
    /// faster than the storage is written are saved together, the last one winning.
    /// </summary>
    /// <param name="change">Builds the new settings from the current ones.</param>
    /// <returns>Done once the change is saved.</returns>
    Task UpdateAsync(Func<AppearanceSettings, AppearanceSettings> change);

    /// <summary>
    /// The settings were changed: the old and the new ones. Maybe raised off the UI thread.
    /// </summary>
    event Action<AppearanceSettings, AppearanceSettings>? Changed;
}
