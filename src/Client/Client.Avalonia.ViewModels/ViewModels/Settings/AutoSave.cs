using System;
using System.Reactive.Linq;
using System.Threading.Tasks;

namespace Client.ViewModels.Settings;

/// <summary>
/// Saves what the user changes on a page of settings, one change after another, and not what the page fills in by
/// itself.
/// </summary>
/// <param name="isLoaded">
/// The page shows the saved settings from the start. Otherwise nothing is saved until <see cref="LoadAsync"/>.
/// </param>
internal sealed class AutoSave(Func<Task> save, bool isLoaded)
{
    /// <summary>The page fills in its own properties, or has not read what is saved yet.</summary>
    public bool IsPaused { get; private set; } = !isLoaded;

    /// <summary>Reads what is saved and shows it.</summary>
    /// <remarks>
    /// Stays paused when that fails, on purpose: the page does not show what is saved then, and the first change
    /// would write its defaults over it.
    /// </remarks>
    public async Task LoadAsync<T>(Func<Task<T>> read, Action<T> show)
    {
        IsPaused = true;
        show(await read());
        IsPaused = false;
    }

    public void Fill(Action show)
    {
        IsPaused = true;
        show();
        IsPaused = false;
    }

    /// <summary>Saves on every change but those made while paused.</summary>
    public void SaveOn<T>(IObservable<T> changes) => changes
        .Where(_ => !IsPaused)
        .Select(_ => Observable.FromAsync(save))
        .Concat()
        .Subscribe();
}
