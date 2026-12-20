using Client.Application.Coordinator;
using Client.Core.Coordinator;
using Client.Hosting;
using Xunit;

namespace Client.Application.Tests;

public sealed class HostingCertificatePolicyTests
{
    private const string Fingerprint = "AB12CD34EF56AB12CD34EF56AB12CD34EF56AB12CD34EF56AB12CD34EF56AB12";
    private const string Other = "0012CD34EF56AB12CD34EF56AB12CD34EF56AB12CD34EF56AB12CD34EF56AB12";

    private static UntrustedCertificate Presented(string fingerprint, string? known = null) =>
        new(new ServerCertificateModel("example.org", 26666, fingerprint, "CN=example.org",
            DateTimeOffset.UtcNow.AddYears(1)), known);

    [Fact]
    public void TrustOnFirstUse_TrustsTheFirstCertificateOnly()
    {
        Assert.True(CertificatePolicy.TrustOnFirstUse.Accepts(Presented(Fingerprint)));
        Assert.False(CertificatePolicy.TrustOnFirstUse.Accepts(Presented(Other, known: Fingerprint)));
    }

    [Fact]
    public void Pinned_TrustsItsFingerprintWrittenAnyWay()
    {
        var colons = string.Join(':', Enumerable.Range(0, 32).Select(i => Fingerprint.Substring(i * 2, 2)));
        var policy = CertificatePolicy.Pinned(colons.ToLowerInvariant());

        Assert.True(policy.Accepts(Presented(Fingerprint)));
        Assert.True(policy.Accepts(Presented(Fingerprint, known: Other)));
        Assert.False(policy.Accepts(Presented(Other)));
    }

    [Fact]
    public void Pinned_RefusesWhatIsNotAFingerprint() =>
        Assert.Throws<ArgumentException>(() => CertificatePolicy.Pinned("AB:CD"));

    [Fact]
    public void SystemOnly_TrustsNothingTheSystemDoesNot() =>
        Assert.False(CertificatePolicy.SystemOnly.Accepts(Presented(Fingerprint)));

    [Theory]
    [InlineData(CoordinatorState.TimedOut, false)]
    [InlineData(CoordinatorState.Failed, false)]
    [InlineData(CoordinatorState.Rejected, false)]
    [InlineData(CoordinatorState.OnlineLimitReached, false)]
    [InlineData(CoordinatorState.Denied, true)]
    [InlineData(CoordinatorState.DeviceEnded, true)]
    [InlineData(CoordinatorState.LoginRefused, true)]
    public void OnlyWhatTryingAgainCannotChange_StopsTheClient(CoordinatorState state, bool isFinal) =>
        Assert.Equal(isFinal, FlowRateClient.IsFinal(state));
}
