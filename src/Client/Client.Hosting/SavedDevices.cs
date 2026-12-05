using System.Globalization;
using Client.Application.Ports;

namespace Client.Hosting;

/// <summary>A device an account logs in as, with the account and the coordinator it belongs to.</summary>
internal sealed record SavedDevice(Guid DeviceId, string KeyName, int UserId, string CoordinatorId);

/// <summary>
/// The devices of the profiles, in the secret vault next to their keys: whoever has one may log in as the account.
/// </summary>
internal sealed class SavedDevices(ISecretVault vault)
{
    private const string Prefix = "flowrate-host-device-";

    public async Task<SavedDevice?> LoadAsync(string profile)
    {
        var parts = (await vault.LoadAsync(Prefix + profile))?.Split('\n');
        return parts is [var deviceId, var keyName, var userId, var coordinatorId]
               && Guid.TryParse(deviceId, out var id)
               && int.TryParse(userId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var user)
            ? new SavedDevice(id, keyName, user, coordinatorId)
            : null;
    }

    public Task SaveAsync(string profile, SavedDevice device) =>
        vault.SaveAsync(Prefix + profile, string.Join('\n', device.DeviceId.ToString("D"), device.KeyName,
            device.UserId.ToString(CultureInfo.InvariantCulture), device.CoordinatorId));

    public Task ForgetAsync(string profile) => vault.DeleteAsync(Prefix + profile);
}
