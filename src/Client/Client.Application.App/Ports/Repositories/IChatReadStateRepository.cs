using Client.Core.Chat;

namespace Client.Application.Ports.Repositories;

/// <summary>
/// Read positions this device kept itself before the server counted unread messages. They are only read once,
/// handed over to the server and deleted; nothing new is written.
/// </summary>
public interface IChatReadStateRepository
{
    Task<IReadOnlyList<ChatReadState>> GetAsync(string coordinatorInstanceId, int userId);
    Task SetAsync(string coordinatorInstanceId, int userId, ChatReadState state);
    Task DeleteAsync(string coordinatorInstanceId, int userId);
}
