using Client.Core.Settings;

namespace Client.ViewModels.Settings.Pages;

/// <summary>A level of noise suppression as the settings list it.</summary>
public sealed record NoiseSuppressionItem(NoiseSuppressionLevel Level, string Title);
