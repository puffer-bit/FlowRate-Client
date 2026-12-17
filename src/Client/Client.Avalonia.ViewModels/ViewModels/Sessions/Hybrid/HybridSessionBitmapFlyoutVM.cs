using Client.Core.Users;

using ReactiveUI;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Hybrid;

public class HybridSessionBitmapFlyoutVM : ReactiveObject
{
    public float MaxVolume => (float)PeerPlayback.MaxVolume;

    public float Volume
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
        }
    }

    public bool IsMuted
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public ReactiveCommand<RxVoid, RxVoid> ToggleMute { get; set; }

    private float PreMuteVolume { get; set; }

    public HybridSessionBitmapFlyoutVM()
    {
        ToggleMute = ReactiveCommand.Create(ToggleMuteState);

        Volume = (float)0.4;
    }

    private void ToggleMuteState()
    {
        if (!IsMuted)
        {
            PreMuteVolume = Volume;
            Volume = 0;
            IsMuted = true;
        }
        else
        {
            Volume = PreMuteVolume;
            IsMuted = false;
        }
    }
}
