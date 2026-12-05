using Client.Api;

namespace Client.Hosting;

/// <summary>What the host tells the server about itself; everything has a default.</summary>
public sealed class FlowRateClientOptions
{
    /// <summary>
    /// The name of the device in the list of sessions of the account. The name of the machine by default, which in a
    /// container is the id of the container: give a name there, such as "Music bot".
    /// </summary>
    public string? DeviceName { get; set; }

    /// <summary>The version of the host, such as "1.2.0". By default the version of the entry assembly.</summary>
    public string? AppVersion { get; set; }

    /// <summary>All of it at once, in place of the two above and the platform of the machine.</summary>
    public ClientInfo? Client { get; set; }
}
