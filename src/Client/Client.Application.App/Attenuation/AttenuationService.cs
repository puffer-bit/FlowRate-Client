using Client.Application.Ports.Repositories;
using Client.Core.Settings;
using Microsoft.Extensions.Logging;

namespace Client.Application.Attenuation;

/// <summary>The settings of the attenuation, applied to the controller and to the other applications.</summary>
public interface IAttenuationService
{
    /// <summary>Whether this platform can make the system and the other applications quieter.</summary>
    bool IsSystemSupported { get; }

    Task<AttenuationSettings> GetAsync();

    /// <summary>Applies the stored settings and gives back what a crash left lowered. Called once at the start.</summary>
    Task LoadAsync();

    Task SaveAsync(AttenuationSettings settings);
}

public sealed partial class AttenuationService : IAttenuationService
{
    private readonly IAttenuationSettingsRepository _repository;
    private readonly IAttenuationController _controller;
    private readonly SystemAudioAttenuator _system;
    private readonly ILogger<AttenuationService> _logger;

    public AttenuationService(IAttenuationSettingsRepository repository, IAttenuationController controller,
        SystemAudioAttenuator system, ILogger<AttenuationService> logger)
    {
        _repository = repository;
        _controller = controller;
        _system = system;
        _logger = logger;

        if (_system.IsSupported)
            _controller.FactorChanged += (target, factor) =>
            {
                if (target == AttenuationTarget.System)
                    _system.Apply(factor);
            };
    }

    public bool IsSystemSupported => _system.IsSupported;

    public Task<AttenuationSettings> GetAsync() => _repository.GetAsync();

    public async Task LoadAsync()
    {
        try
        {
            Apply(await _repository.GetAsync());
        }
        catch (Exception exception)
        {
            LogLoadFailed(exception);
        }

        if (_system.IsSupported)
            await Task.Run(_system.Recover);
    }

    public async Task SaveAsync(AttenuationSettings settings)
    {
        Apply(settings);
        await _repository.SaveAsync(settings);
    }

    private void Apply(AttenuationSettings settings)
    {
        _system.SetExcludedApps(settings.ExcludedApps);
        _controller.Apply(settings);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not load the attenuation settings")]
    private partial void LogLoadFailed(Exception exception);
}
