using Client.Api;

namespace Client.Hosting;

/// <summary>What the host tells the server about itself, and where it keeps its state; everything has a default.</summary>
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

    /// <summary>
    /// The folder the host keeps its state in: the device it logs in as with its key (<c>secrets.json</c>) and the
    /// certificates it trusted (<c>certificates.json</c>), readable by the owner only. It must outlive the process,
    /// such as a volume of the container. Without it the state is kept in memory, and each start logs in from
    /// scratch. Storage registered by the host itself, an <c>ISecretVault</c> and an
    /// <c>ITrustedCertificatesRepository</c>, comes in place of both.
    /// </summary>
    public string? StateDirectory { get; set; }
}
