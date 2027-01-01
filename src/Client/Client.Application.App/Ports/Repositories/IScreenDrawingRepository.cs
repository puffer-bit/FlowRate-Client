namespace Client.Application.Ports.Repositories;

/// <summary>Who may draw on the screens we share.</summary>
public interface IScreenDrawingRepository
{
    /// <summary>What the user chose for the last share, on any server.</summary>
    Task<bool> CanViewersDrawAsync();
    Task SetCanViewersDrawAsync(bool canDraw);

    /// <param name="accountUserId">Our account on that server.</param>
    Task<IReadOnlyCollection<int>> GetForbiddenAsync(string coordinatorInstanceId, int accountUserId);
    Task SetForbiddenAsync(string coordinatorInstanceId, int accountUserId, int userId, bool isForbidden);
}
