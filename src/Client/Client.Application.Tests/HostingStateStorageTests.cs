using Client.Application.Ports;
using Client.Application.Ports.Repositories;
using Client.Core.Coordinator;
using Client.Hosting;
using Client.Hosting.Storage;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Client.Application.Tests;

public sealed class HostingStateStorageTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "flowrate-hosting-tests", Guid.NewGuid().ToString("N"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ServerCertificateModel Certificate(string host = "Server.Example", string fingerprint = "ab01") =>
        new(host, 26666, fingerprint, "CN=server", DateTimeOffset.UtcNow.AddYears(1));

    [Fact]
    public async Task FileSecretVault_KeepsSecretsForTheNextStart()
    {
        await new FileSecretVault(_directory).SaveAsync("device", "key", Ct);
        var vault = new FileSecretVault(_directory);

        Assert.Equal("key", await vault.LoadAsync("device", Ct));
        await vault.DeleteAsync("device", Ct);
        Assert.Null(await new FileSecretVault(_directory).LoadAsync("device", Ct));
        Assert.False(vault.IsProtected);
    }

    [Fact]
    public async Task FileSecretVault_WritesAFileOnlyTheOwnerReads_AndLeavesNoTemporaryOne()
    {
        await new FileSecretVault(_directory).SaveAsync("device", "key", Ct);

        var path = Path.Combine(_directory, FileSecretVault.FileName);
        Assert.Equal(new[] { path }, Directory.GetFiles(_directory));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(_directory));
        }
    }

    [Fact]
    public async Task FileSecretVault_WithoutAFile_HasNoSecrets()
    {
        var vault = new FileSecretVault(_directory);

        Assert.Null(await vault.LoadAsync("device", Ct));
        await vault.DeleteAsync("device", Ct);
        Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public async Task InMemorySecretVault_SavesLoadsAndDeletes()
    {
        var vault = new InMemorySecretVault();

        await vault.SaveAsync("device", "key", Ct);
        Assert.Equal("key", await vault.LoadAsync("device", Ct));
        await vault.DeleteAsync("device", Ct);
        Assert.Null(await vault.LoadAsync("device", Ct));
    }

    [Fact]
    public async Task FileTrustedCertificates_KeepCertificatesForTheNextStart()
    {
        var first = new FileTrustedCertificates(_directory);
        await first.SaveAsync(Certificate());
        await first.BindCoordinatorAsync("server.example", 26666, "coordinator");

        var saved = await new FileTrustedCertificates(_directory).GetAsync("SERVER.example", 26666);

        Assert.NotNull(saved);
        Assert.Equal("server.example", saved.Host);
        Assert.Equal("AB01", saved.Fingerprint);
        Assert.Equal("coordinator", saved.CoordinatorId);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(Path.Combine(_directory, FileTrustedCertificates.FileName)));
    }

    [Fact]
    public async Task TrustedCertificates_ReplaceTheOneOfTheAddress_AndRemoveIt()
    {
        var certificates = new FileTrustedCertificates(_directory);
        await certificates.SaveAsync(Certificate());
        await certificates.BindCoordinatorAsync("server.example", 26666, "coordinator");
        await certificates.SaveAsync(Certificate("server.example", "cd02"));

        var all = await certificates.GetAllAsync();
        Assert.Equal("CD02", Assert.Single(all).Fingerprint);
        Assert.Null(all[0].CoordinatorId);

        await certificates.RemoveAsync("Server.Example", 26666);
        Assert.Empty(await new FileTrustedCertificates(_directory).GetAllAsync());
    }

    [Fact]
    public async Task InMemoryTrustedCertificates_WriteNoFiles()
    {
        var certificates = new InMemoryTrustedCertificates();

        await certificates.SaveAsync(Certificate());

        Assert.NotNull(await certificates.GetAsync("server.example", 26666));
        Assert.Null(await certificates.GetAsync("server.example", 1));
    }

    [Fact]
    public void AddFlowRateClient_KeepsStateInMemory_WithoutAFolder()
    {
        using var provider = new ServiceCollection().AddLogging().AddFlowRateClient().BuildServiceProvider();

        Assert.IsType<InMemorySecretVault>(provider.GetRequiredService<ISecretVault>());
        Assert.IsType<InMemoryTrustedCertificates>(provider.GetRequiredService<ITrustedCertificatesRepository>());
    }

    [Fact]
    public void AddFlowRateClient_KeepsStateInFiles_OfTheFolder()
    {
        using var provider = new ServiceCollection().AddLogging()
            .AddFlowRateClient(options => options.StateDirectory = _directory).BuildServiceProvider();

        Assert.IsType<FileSecretVault>(provider.GetRequiredService<ISecretVault>());
        Assert.IsType<FileTrustedCertificates>(provider.GetRequiredService<ITrustedCertificatesRepository>());
    }

    [Fact]
    public void AddFlowRateClient_TakesStorageOfTheHost_RegisteredBeforeOrAfter()
    {
        var vault = new InMemorySecretVault();
        var certificates = new InMemoryTrustedCertificates();
        using var provider = new ServiceCollection().AddLogging()
            .AddSingleton<ISecretVault>(vault)
            .AddFlowRateClient(options => options.StateDirectory = _directory)
            .AddSingleton<ITrustedCertificatesRepository>(certificates)
            .BuildServiceProvider();

        Assert.Same(vault, provider.GetRequiredService<ISecretVault>());
        Assert.Same(certificates, provider.GetRequiredService<ITrustedCertificatesRepository>());
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }
}
