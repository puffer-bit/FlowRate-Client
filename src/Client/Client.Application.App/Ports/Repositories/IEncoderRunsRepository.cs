using Client.Core.Media;

namespace Client.Application.Ports.Repositories;

/// <summary>How the encoders of this device coped with the screen shares before.</summary>
public interface IEncoderRunsRepository
{
    Task<IReadOnlyList<EncoderRun>> GetAsync();

    /// <summary>Takes the place of the earlier run of the encoder at the same height and rate.</summary>
    Task SaveAsync(EncoderRun run);
}
