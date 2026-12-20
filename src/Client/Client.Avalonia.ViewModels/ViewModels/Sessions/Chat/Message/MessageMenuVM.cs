using System;
using System.Reactive.Linq;
using System.Threading.Tasks;
using ReactiveUI;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Chat;

/// <summary>
/// What the message menu acts on: the text, link, picture or file under the pointer, and the copying and saving
/// of them. The view fills it in as the menu opens.
/// </summary>
public sealed class MessageMenuVM : ReactiveObject
{
    /// <summary>
    /// What the copy item copies: the selection, or the whole text without one. Set by the view when the menu opens.
    /// </summary>
    public string? CopyText
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool IsTextSelected
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool HasCopyText => CopyText != null;

    public void SetCopyText(string? text, bool isTextSelected)
    {
        CopyText = text;
        IsTextSelected = isTextSelected;
        this.RaisePropertyChanged(nameof(HasCopyText));
    }

    /// <summary>
    /// The link the menu was opened over, as it is written in the message; null when it was opened elsewhere.
    /// Set by the view before the menu opens.
    /// </summary>
    public string? CopyLinkText
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(HasCopyLink));
        }
    }

    public bool HasCopyLink => CopyLinkText != null;

    /// <summary>The image under the pointer when the menu opens.</summary>
    public ChatImageVM? CopyImageTarget
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(HasCopyImage));
        }
    }

    public bool HasCopyImage => CopyImageTarget != null;

    /// <summary>The file under the pointer when the menu opens.</summary>
    public ChatFileVM? ContextFile
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(HasContextFile));
        }
    }

    public bool HasContextFile => ContextFile != null;

    public Interaction<RxVoid, RxVoid> CloseInteraction { get; } = new();
    public Interaction<string, RxVoid> CopyTextInteraction { get; } = new();
    public Interaction<ChatImageVM, RxVoid> CopyImageInteraction { get; } = new();
    public Interaction<ChatImageVM, RxVoid> SaveImageInteraction { get; } = new();

    // An action may come with no menu open, such as a reply by a swipe, and then no view handles the
    // interaction: unhandled, it throws, and the action would be lost without a word
    public async Task CloseAsync()
    {
        try
        {
            await CloseInteraction.Handle(RxVoid.Default);
        }
        catch (UnhandledInteractionException<RxVoid, RxVoid>)
        {
            // No menu is open, so no view handles it: there is nothing to close
        }
    }

    // The menu items are bound to these methods, so a message does not need commands of its own
    public void Copy() => _ = CopyAsync(CopyText);

    public void CopyLink() => _ = CopyAsync(CopyLinkText);

    public void CopyImage() => _ = WithImageAsync(CopyImageInteraction);

    public void SaveImageAs() => _ = WithImageAsync(SaveImageInteraction);

    public void SaveFileAs() => _ = SaveFileAsAsync();

    private async Task CopyAsync(string? text)
    {
        await CloseAsync();

        if (text != null)
            await CopyTextInteraction.Handle(text);
    }

    private async Task WithImageAsync(Interaction<ChatImageVM, RxVoid> interaction)
    {
        var image = CopyImageTarget;
        await CloseAsync();

        if (image != null)
            await interaction.Handle(image);
    }

    private async Task SaveFileAsAsync()
    {
        var file = ContextFile;
        await CloseAsync();

        if (file is { IsDownloading: false })
            file.DownloadCommand.Execute().Subscribe();
    }
}
