using Client.Core.Settings;

namespace Client.Application.Coordinator;

/// <summary>
/// How a connect logs in. A device the account knows signs a challenge; every other way adds a new device to the
/// account, which the reconnects then log in as. <see cref="IsTemporary"/> devices keep their key in memory only and
/// end after a day without a login.
/// </summary>
public abstract record LoginPlan(bool IsTemporary = false)
{
    /// <summary>How a saved account logs in without asking; null when it cannot and the user has to log in.</summary>
    public static LoginPlan? For(SavedUserModel user) =>
        user is { DeviceId: { } deviceId, DeviceKey: { } key } ? new DeviceLoginPlan(deviceId, key) : null;
}

/// <summary>A device of the account, with the name of its key in the key store.</summary>
public sealed record DeviceLoginPlan(Guid DeviceId, string KeyName, bool Temporary = false) : LoginPlan(Temporary);

/// <summary>A new account, made by this device; the server picks its name.</summary>
public sealed record RegisterLoginPlan : LoginPlan;

/// <summary>The recovery phrase of the account; it alone adds the device.</summary>
public sealed record RecoveryLoginPlan(string Phrase, bool Temporary = false) : LoginPlan(Temporary);

/// <summary>The username; the password and one-time code are asked through the login prompt.</summary>
public sealed record UsernameLoginPlan(string Username, bool Temporary = false) : LoginPlan(Temporary);

/// <summary>A one-time login code from the control panel.</summary>
public sealed record LoginCodeLoginPlan(string Code, bool Temporary = false) : LoginPlan(Temporary);

/// <summary>Waits for a device of the account to approve this one, by the code it shows.</summary>
public sealed record DeviceLinkLoginPlan(bool Temporary = false) : LoginPlan(Temporary);

/// <summary>The code a new device shows to be added by a device of the account.</summary>
public sealed record DeviceLinkCode(string Code, DateTimeOffset ExpiresAt);
