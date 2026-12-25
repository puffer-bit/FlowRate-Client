using System;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Client.Images;
using Shared.Enums;
using Client.Core.Coordinator;
using Client.Services;
using Client.Avalonia.Localization;
using Avalonia.Media;
using Client.ViewModels.Sessions.Chat;
using ReactiveUI;
using Shared.Validation;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Profile;

/// <summary>
/// An image the user picked for an avatar, shared by the profile dialogs.
/// </summary>
public sealed class AvatarPickerVM : ReactiveObject, IDisposable
{
    private const long AvatarMaxFileSize = 8 * 1024 * 1024;

    private readonly IAvatarService _avatars;

    public IImage? Avatar
    {
        get;
        private set
        {
            var previous = field;
            this.RaiseAndSetIfChanged(ref field, value);

            if (!ReferenceEquals(previous, value))
                (previous as IDisposable)?.Dispose();
        }
    }

    /// <summary>
    /// The picked image as it goes to the server; null when none is picked.
    /// </summary>
    public PreparedAvatar? Picked { get; private set; }

    public string? AvatarError
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// Asks the view for an image file, or gets null when the user changed their mind.
    /// </summary>
    public Interaction<RxVoid, PickedFile?> PickAvatarFile { get; } = new();

    public Interaction<AvatarEditSession, PreparedAvatar?> EditAvatar { get; } = new();

    public ReactiveCommand<RxVoid, RxVoid> ChooseAvatarCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> RemoveAvatarCommand { get; }

    public AvatarPickerVM(IAvatarService avatars)
    {
        _avatars = avatars;

        ChooseAvatarCommand = ReactiveCommand.CreateFromTask(ChooseAvatarAsync);
        RemoveAvatarCommand = ReactiveCommand.Create(Clear,
            this.WatchProperty(nameof(Avatar), vm => vm.Avatar).Select(avatar => avatar != null));
    }

    public void Clear()
    {
        Picked = null;
        Avatar = null;
        AvatarError = null;
    }

    /// <summary>
    /// Tells under the avatar why the server did not take it; nothing for a result that needs no words there.
    /// </summary>
    public void ShowResult(RequestResult result) => AvatarError = result switch
    {
        { IsSuccess: true } => null,
        { Error: ErrorCode.UploadNotFound } => Strings.Get("profile.avatar.uploadFailed"),
        { Error: ErrorCode.UserNotFound } => Strings.Get("profile.name.userNotConnected"),
        { Error: ErrorCode.TimedOut } => Strings.Get("profile.name.timedOut"),
        // The main window tells why; the picture stays picked for another try
        { IsRejected: true } => null,
        _ => Strings.Format("profile.avatar.notChanged", ("reason", result))
    };

    private async Task ChooseAvatarAsync()
    {
        var file = await PickAvatarFile.Handle(RxVoid.Default);

        if (file == null)
            return;

        AvatarError = null;

        if (file.Size > AvatarMaxFileSize)
        {
            AvatarError = Strings.Format("profile.avatar.tooLarge", ("size", AvatarMaxFileSize / (1024 * 1024)));
            return;
        }

        using var editor = await _avatars.OpenEditorAsync(file.Open);
        if (editor != null)
        {
            var edited = await EditAvatar.Handle(editor);
            if (edited != null)
            {
                Picked = edited;
                Avatar = edited.Picture;
            }
            return;
        }

        var (prepared, rejection) = await _avatars.PrepareAsync(file.Open);
        if (prepared == null)
        {
            AvatarError = rejection == AvatarRejection.AnimationTooLarge
                ? Strings.Format("profile.avatar.animationTooLarge", ("size", Limits.AvatarMaxSize / (1024 * 1024)))
                : Strings.Get("profile.avatar.notAnImage");
            return;
        }

        Picked = prepared;
        Avatar = prepared.Picture;
    }

    public void Dispose()
    {
        Picked = null;
        Avatar = null;
    }
}
