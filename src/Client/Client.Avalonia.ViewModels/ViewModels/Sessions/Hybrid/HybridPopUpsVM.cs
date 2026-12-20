using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using Client.Application.Sounds;
using Client.ViewModels.Notifications;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// The pop-ups shown over the session. Errors and warnings also play a sound, wherever they come from.
/// </summary>
public sealed class HybridPopUpsVM
{
    private readonly ISoundService _sounds;

    public ObservableCollection<NotificationPopUpVM> Items { get; } = new();

    public HybridPopUpsVM(ISoundService sounds)
    {
        _sounds = sounds;
        Items.CollectionChanged += OnItemsChanged;
    }

    /// <param name="tag">Identifies the kind of pop-up, so a repeated one replaces the previous instead of piling up.</param>
    public void Show(NotificationPopUpVM.PopUpType type, string text, string tag) =>
        Items.Add(new NotificationPopUpVM(type, text, Items, tag));

    public void ShowError(string text, string tag) => Show(NotificationPopUpVM.PopUpType.Error, text, tag);

    /// <summary>Any failure to start, switch or watch a screen or a camera.</summary>
    public void ShowBroadcastError(string text) => ShowError(text, "BroadcastFailed");

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is null)
            return;

        var popUps = e.NewItems.OfType<NotificationPopUpVM>().ToList();
        if (popUps.Any(item => item.Type == NotificationPopUpVM.PopUpType.Error))
            _sounds.Play(SoundEvent.Error);
        else if (popUps.Any(item => item.Type == NotificationPopUpVM.PopUpType.Warning))
            _sounds.Play(SoundEvent.Warning);
    }
}
