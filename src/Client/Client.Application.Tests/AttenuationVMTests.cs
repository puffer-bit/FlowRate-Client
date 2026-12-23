using Client.Application.Attenuation;
using Client.Core.Settings;
using Client.ViewModels.Settings.Pages;
using Xunit;

namespace Client.Application.Tests;

public sealed class AttenuationVMTests
{
    private sealed class Service : IAttenuationService
    {
        public AttenuationSettings Stored { get; set; } = new();
        public List<AttenuationSettings> Saved { get; } = [];
        public bool IsSystemSupported { get; init; }
        public Task<AttenuationSettings> GetAsync() => Task.FromResult(Stored);
        public Task LoadAsync() => Task.CompletedTask;

        public Task SaveAsync(AttenuationSettings settings)
        {
            Saved.Add(settings);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ShowsTheStoredSettingsWithoutSavingThem()
    {
        var service = new Service
        {
            Stored = new AttenuationSettings
            {
                UiSounds = new AttenuationGroup { WhenISpeak = true, WhenISpeakAmount = 0.3 },
                ExcludedApps = ["game.exe", "obs"]
            }
        };
        var vm = new AttenuationVM(service);

        await vm.LoadAsync();
        await Task.Delay(500, TestContext.Current.CancellationToken);

        Assert.True(vm.UiSounds.WhenISpeak);
        Assert.Equal(30, vm.UiSounds.WhenISpeakPercent);
        Assert.True(vm.Media.WhenOthersSpeak);
        Assert.Equal($"game.exe{Environment.NewLine}obs", vm.ExcludedAppsText);
        Assert.Empty(service.Saved);
    }

    [Fact]
    public async Task ChangesAreSavedOnceTheSlidersStop()
    {
        var service = new Service();
        var vm = new AttenuationVM(service);
        await vm.LoadAsync();

        vm.System.WhenOthersSpeak = true;
        vm.System.WhenOthersSpeakPercent = 70;
        vm.System.WhenOthersSpeakPercent = 80;
        vm.ExcludedAppsText = " spotify \n\n game.exe ";
        await Task.Delay(1000, TestContext.Current.CancellationToken);

        var saved = Assert.Single(service.Saved);
        Assert.True(saved.System.WhenOthersSpeak);
        Assert.Equal(0.8, saved.System.WhenOthersSpeakAmount, 6);
        Assert.Equal(["spotify", "game.exe"], saved.ExcludedApps);
        Assert.True(saved.Media.WhenOthersSpeak);
    }

    [Fact]
    public void TheSystemRowsFollowThePlatform()
    {
        Assert.False(new AttenuationVM(new Service()).IsSystemSupported);
        Assert.True(new AttenuationVM(new Service { IsSystemSupported = true }).IsSystemSupported);
    }
}
