using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Application.Sounds;
using Client.Avalonia.Localization;
using Client.Core.Coordinator;
using Client.Services;
using Client.ViewModels.Notifications;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// Being away from the keyboard in the session we are in, and the pokes of the others.
/// </summary>
public partial class ActiveHybridSessionVM
{
    /// <summary>
    /// Away stays the way the user left it on this coordinator: asked of the connection as the session is joined,
    /// which tells the server again on every new transport. Runs before the voice starts, which then starts with
    /// the microphone off, since the voices are.
    /// </summary>
    private async Task RestoreAfkAsync()
    {
        var (isAfk, reason) = _connection.IsAfk
            ? (true, _connection.AfkReason)
            : await _coordinatorStates.GetAfkAsync(CoordinatorInstanceId);

        if (!isAfk)
            return;

        await _connection.SetAfkAsync(true, reason);
        await SilenceForAfkAsync();
        ShowAfk();
    }

    /// <summary>
    /// Goes away with the reason typed in the bar, or comes back. Remembered on this coordinator, as the mutes are.
    /// Away no voice is heard (the sound of screens still is) and the microphone is always off; back, both return to what the user chose for them.
    /// </summary>
    private async Task ToggleAfk()
    {
        var isAfk = !_connection.IsAfk;

        // Back, the voices and the microphone return while the mark of being away still stands for them,
        // so neither we nor the others see them blink off between the answers of the server
        if (!isAfk)
            await RestoreAfterAfkAsync();

        var result = await _connection.SetAfkAsync(isAfk, isAfk ? StatusBar.AfkReasonDraft : null);

        ShowAfk();
        await _coordinatorStates.SetAfkAsync(CoordinatorInstanceId, isAfk, _connection.AfkReason);

        // Kept here anyway; a rejection is reported by the main window
        if (!(result.IsSuccess || result.IsRejected))
            ShowPopUp(NotificationPopUpVM.PopUpType.Error, Strings.Format("hybrid.afk.failed", ("reason", result)),
                "AfkFailed");

        _sounds.Play(isAfk ? SoundEvent.Afk : SoundEvent.Undeafen);

        if (isAfk)
            await SilenceForAfkAsync();
    }

    // Not remembered as the choice of the user: the voices and the microphone are only off for as long as the user is away
    private async Task SilenceForAfkAsync()
    {
        if (!_connection.IsSoundMuted)
            await SetSoundMutedAsync(true);

        if (_hybridSession.IsVoiceStarted && !_hybridSession.IsMicrophoneMuted)
            await SetMicrophoneMutedAsync(true);
    }

    private async Task RestoreAfterAfkAsync()
    {
        if (_connection.IsSoundMuted && !await _coordinatorStates.IsSoundMutedAsync(CoordinatorInstanceId))
            await SetSoundMutedAsync(false);

        if (_hybridSession.IsVoiceStarted && !_connection.IsSoundMuted)
            await RestoreMicrophoneAsync();
    }

    private void ShowAfk()
    {
        StatusBar.IsAfk = _connection.IsAfk;
        StatusBar.AfkReason = _connection.AfkReason;

        // The next time the user goes away, the last reason is offered again
        if (_connection.AfkReason is { } reason)
            StatusBar.AfkReasonDraft = reason;
    }

    // Raised on socket threads
    private void OnPoked(PeerPokedEvent poked)
    {
        if (poked.SessionId == Model.Id)
            Dispatcher.UIThread.Post(async () => await ShowPokeAsync(poked));
    }

    private async Task ShowPokeAsync(PeerPokedEvent poked)
    {
        if (IsClosed)
            return;

        var initiator = await _coordinatorSession.GetUser(poked.InitiatorUserId);
        var name = initiator?.Username ?? poked.InitiatorUserId.ToString();

        _sounds.Play(SoundEvent.Poke);
        _notifications.Show(NotificationType.Info, Strings.Format("hybrid.poked.title", ("user", name)),
            poked.Message ?? Strings.Get("hybrid.poked.noMessage"));
    }
}
