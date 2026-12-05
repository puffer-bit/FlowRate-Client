using Client.Application.Coordinator;

namespace Client.Hosting;

/// <summary>
/// What a host does with a certificate the system cannot verify, such as the self-signed one a server makes for
/// itself. A certificate the system verifies is always accepted, whatever the policy.
/// </summary>
public abstract record CertificatePolicy
{
    private protected CertificatePolicy()
    {
    }

    /// <summary>Only certificates the system verifies: a server with a self-signed one cannot be reached.</summary>
    public static CertificatePolicy SystemOnly { get; } = new SystemOnlyPolicy();

    /// <summary>
    /// Trusts the first certificate a server presents and remembers it for its address, as a user who checked it
    /// would; a different one later is refused, since it may be someone in between. A server that really changed its
    /// certificate needs <see cref="Pinned"/> with the new fingerprint, or its remembered certificate removed.
    /// </summary>
    public static CertificatePolicy TrustOnFirstUse { get; } = new FirstUsePolicy();

    /// <summary>
    /// Trusts the certificate with this fingerprint only, the SHA-256 the server writes to its log at start:
    /// hex, with or without colons or spaces, in any case.
    /// </summary>
    public static CertificatePolicy Pinned(string fingerprint)
    {
        var normalized = Normalize(fingerprint);
        return normalized.Length == 64 && normalized.All(char.IsAsciiHexDigit)
            ? new PinnedPolicy(normalized)
            : throw new ArgumentException("A SHA-256 fingerprint is 64 hex digits.", nameof(fingerprint));
    }

    /// <summary>Whether the certificate may be trusted and remembered for its address.</summary>
    internal abstract bool Accepts(UntrustedCertificate certificate);

    internal static string Normalize(string fingerprint) =>
        string.Concat(fingerprint.Where(c => c is not (':' or ' ' or '-'))).ToUpperInvariant();

    private sealed record SystemOnlyPolicy : CertificatePolicy
    {
        internal override bool Accepts(UntrustedCertificate certificate) => false;
    }

    private sealed record FirstUsePolicy : CertificatePolicy
    {
        internal override bool Accepts(UntrustedCertificate certificate) => !certificate.IsChanged;
    }

    private sealed record PinnedPolicy(string Fingerprint) : CertificatePolicy
    {
        internal override bool Accepts(UntrustedCertificate certificate) =>
            Normalize(certificate.Certificate.Fingerprint) == Fingerprint;
    }
}
