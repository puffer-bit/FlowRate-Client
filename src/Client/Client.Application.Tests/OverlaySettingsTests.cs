using System.Reactive.Threading.Tasks;
using Client.Application.Ports.Repositories;
using Client.Application.Settings;
using Client.Core.Settings;
using Client.ViewModels.Settings.Pages;
using Xunit;

namespace Client.Application.Tests;

public sealed class OverlaySettingsTests
{
    private readonly MemoryOverlay _repository = new();
    private readonly OverlaySettingsService _service;
    private readonly HotKeysService _hotKeys = new(new MemoryHotKeys());

    public OverlaySettingsTests()
    {
        _service = new OverlaySettingsService(_repository);
    }

    [Fact]
    public async Task FastChanges_LeaveTheLastOneSaved()
    {
        _repository.Gate = new TaskCompletionSource();
        var saves = new[] { 0.6, 0.7, 0.8 }
            .Select(scale => _service.SaveSettingsAsync(new OverlaySettings { Scale = scale })).ToList();
        _repository.Gate.SetResult();
        await Task.WhenAll(saves);

        Assert.Equal(0.8, _repository.Value.Scale);
    }

    [Fact]
    public async Task Page_SavesWhatTheUserChanges_AndNotWhatItShows()
    {
        _repository.Value = new OverlaySettings { IsEnabled = true, MembersCorner = OverlayCorner.TopRight, Scale = 1.2 };
        await _service.ApplyAsync();
        using var page = new OverlayControlVM(_service, _hotKeys);
        await page.LoadCommand.Execute().ToTask();

        Assert.True(page.IsOverlayEnabled);
        Assert.Equal((int)OverlayCorner.TopRight, page.MembersCornerIndex);
        Assert.Equal(120, page.ScalePercent);
        Assert.Equal(0, _repository.Saves);

        page.NotificationsCornerIndex = (int)OverlayCorner.BottomLeft;
        Assert.Equal(OverlayCorner.BottomLeft, _service.Current.NotificationsCorner);
        Assert.Equal(OverlayCorner.TopRight, _service.Current.MembersCorner);
        Assert.Equal(1, _repository.Saves);

        // Changed in the overlay itself while the page is open
        await _service.SaveSettingsAsync(_service.Current with { Scale = 0.9 });
        Assert.Equal(90, page.ScalePercent);
        Assert.Equal(2, _repository.Saves);
    }

    [Fact]
    public async Task Page_NamesTheKeys_AsTheyAre()
    {
        using var page = new OverlayControlVM(_service, _hotKeys);
        Assert.Equal("Shift+`", page.KeysText);

        await _hotKeys.SaveSettingsAsync(_hotKeys.Current.With(new HotKeyBinding(HotKeyAction.ToggleOverlay, "F10")));
        Assert.Equal("F10", page.KeysText);
    }

    private sealed class MemoryOverlay : IOverlaySettingsRepository
    {
        public OverlaySettings Value { get; set; } = new();
        public int Saves { get; private set; }
        public TaskCompletionSource? Gate { get; set; }

        public Task<OverlaySettings> GetAsync() => Task.FromResult(Value);

        public async Task SaveAsync(OverlaySettings settings)
        {
            if (Gate != null)
                await Gate.Task;
            Value = settings;
            Saves++;
        }
    }

    private sealed class MemoryHotKeys : IHotKeysSettingsRepository
    {
        public Task<HotKeysSettings> GetAsync() => Task.FromResult(new HotKeysSettings());

        public Task SaveAsync(HotKeysSettings settings) => Task.CompletedTask;
    }
}
