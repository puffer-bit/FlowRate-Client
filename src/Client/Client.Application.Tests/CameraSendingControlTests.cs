using System.Reactive.Linq;
using System.Reflection;
using Client.Application.Ports;
using Client.Application.Ports.Repositories;
using Client.Core.Media;
using Client.ViewModels.Settings.Pages;
using Xunit;
using Stub = Client.Application.Tests.HybridSessionNodeWaitingTests.Stub;

namespace Client.Application.Tests;

public sealed class CameraSendingControlTests
{
    private sealed class Preferences : ICameraPreferencesRepository
    {
        public bool Fails;
        public List<CameraPreferences> Saved { get; } = [];

        public Task<CameraPreferences> GetAsync() => Fails
            ? Task.FromException<CameraPreferences>(new InvalidOperationException())
            : Task.FromResult(new CameraPreferences { IsRtxEnabled = false });

        public Task SaveAsync(CameraPreferences preferences)
        {
            Saved.Add(preferences);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task SavesWhatTheUserChanges_ButNothingUntilTheSavedSettingsAreShown()
    {
        var preferences = new Preferences { Fails = true };
        var page = new CameraSendingControlVM(preferences, DispatchProxy.Create<IMediaCapabilities, Stub>());
        using var errors = page.LoadCommand.ThrownExceptions.Subscribe(_ => { });

        // The page shows its defaults, which must not be written over what is saved
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await page.LoadCommand.Execute());
        preferences.Fails = false;
        page.IsRtxEnabled = false;
        page.IsRtxEnabled = true;
        Assert.Empty(preferences.Saved);

        await page.LoadCommand.Execute();
        Assert.False(page.IsRtxEnabled);
        Assert.Empty(preferences.Saved);

        page.IsRtxEnabled = true;
        Assert.True(Assert.Single(preferences.Saved).IsRtxEnabled);

        await page.ResetAllAsync();
        Assert.Equal(2, preferences.Saved.Count);
    }
}
