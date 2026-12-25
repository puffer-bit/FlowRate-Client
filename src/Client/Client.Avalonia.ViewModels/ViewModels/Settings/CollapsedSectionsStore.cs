using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Threading.Tasks;
using Client.Application.Ports.Repositories;

namespace Client.ViewModels.Settings;

/// <summary>
/// The keys of the settings sections that are collapsed, on the desktop tabs and on the phone pages
/// alike. The pages change <see cref="Keys"/> themselves as sections are collapsed and shown; once loaded,
/// every change is saved, in the order it was made.
/// </summary>
public sealed class CollapsedSectionsStore : IDisposable
{
    private readonly ICollapsedSectionsRepository _repository;

    // The last save. The next one waits for it, so they land in the order they were made
    private Task _saving = Task.CompletedTask;
    private bool _isLoaded;

    public CollapsedSectionsStore(ICollapsedSectionsRepository repository) => _repository = repository;

    public ObservableCollection<string> Keys { get; } = new();

    /// <summary>Reads the saved keys and starts saving changes. Once; later calls do nothing.</summary>
    public async Task LoadAsync()
    {
        if (_isLoaded)
            return;
        _isLoaded = true;

        foreach (var key in await _repository.GetAsync())
            Keys.Add(key);
        Keys.CollectionChanged += OnChanged;
    }

    private void OnChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (string key in e.OldItems ?? Array.Empty<string>())
            _saving = Save(_saving, key, false);
        foreach (string key in e.NewItems ?? Array.Empty<string>())
            _saving = Save(_saving, key, true);
    }

    private async Task Save(Task previous, string key, bool isCollapsed)
    {
        // A save that failed does not hold back the ones after it
        await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await _repository.SetAsync(key, isCollapsed);
    }

    public void Dispose() => Keys.CollectionChanged -= OnChanged;
}
