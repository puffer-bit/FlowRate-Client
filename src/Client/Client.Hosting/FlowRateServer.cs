namespace Client.Hosting;

/// <summary>The server a host connects to, and how it treats the certificate of the server.</summary>
/// <param name="Host">The address of the coordinator, a name or an IP.</param>
/// <param name="Port">The port of the coordinator.</param>
/// <param name="Password">The password of the server, when it has one.</param>
public sealed record FlowRateServer(string Host, int Port, string? Password = null)
{
    /// <summary>What to do with a certificate the system cannot verify; trust on first use by default.</summary>
    public CertificatePolicy Certificate { get; init; } = CertificatePolicy.TrustOnFirstUse;

    /// <summary>
    /// The name the device of the account is saved under, so the next start logs in as it. One per account on a
    /// server: two bots of one host on the same server need two. By default the address and the port.
    /// </summary>
    public string? Profile { get; init; }

    internal string ProfileKey => Profile ?? $"{Host}:{Port}";
}
