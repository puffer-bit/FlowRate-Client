namespace Client.ViewModels.Main;

/// <summary>What the platform decides about the startup screen; the defaults are used where it registers none.</summary>
/// <param name="ShowsDevelopmentWarning">Off in the application installed from a store.</param>
public sealed record StartupOptions(bool ShowsDevelopmentWarning = true);
