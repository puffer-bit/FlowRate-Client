using System;
using System.Collections.Generic;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Client.Application.Coordinator;
using Client.Avalonia.Localization;
using Client.Core.Sessions;
using Client.Services;
using ReactiveUI;
using Shared.Enums;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Create;

/// <summary>What the window of a new chat shows.</summary>
public enum CreateStep
{
    /// <summary>People to write to, with a new group above them.</summary>
    Person,

    /// <summary>Picking the members of a group.</summary>
    Members,

    /// <summary>The picture, the name and the members of a group; a group that is edited opens here.</summary>
    Group,

    /// <summary>A text or a voice channel of the server.</summary>
    Channel
}

/// <summary>Where the window opens and what it offers.</summary>
public sealed record CreateSessionOptions
{
    public CreateStep Start { get; init; } = CreateStep.Person;

    /// <summary>The categories a channel can be put into, "no category" with a null id among them.</summary>
    public IReadOnlyList<CategoryChoice> Categories { get; init; } = [];

    /// <summary>The category that is chosen at first.</summary>
    public int? CategoryId { get; init; }

    /// <summary>The group to edit instead of creating anything.</summary>
    public ChatSessionModel? EditedGroup { get; init; }
}

/// <summary>A category a new channel can be put into; the id is null for none.</summary>
public sealed record CategoryChoice(int? Id, string Name);

/// <summary>
/// One window for everything that can be created: a direct chat opens with a click on a person, a group is made in two
/// steps; a channel has a step of its own, opened from the menu of the server or of a category. It also edits a group.
/// </summary>
public sealed partial class CreateSessionWindowVM : ReactiveObject, IDisposable
{
    private readonly ICoordinatorSession _coordinatorSession;
    private readonly CreateSessionOptions _options;
    private readonly CompositeDisposable _disposables = new();
    private bool _disposed;

    /// <summary>The chat that was created, to be opened once the window is closed.</summary>
    public SessionModel? CreatedSession { get; private set; }

    public CreateStep Step
    {
        get;
        private set
        {
            field = value;
            RaiseStep();
        }
    }

    public bool IsPeopleStep => Step is CreateStep.Person or CreateStep.Members;
    public bool IsMembersStep => Step == CreateStep.Members;
    public bool IsGroupStep => Step == CreateStep.Group;
    public bool IsChannelStep => Step == CreateStep.Channel;

    public string DialogTitle => Strings.Get(Step switch
    {
        CreateStep.Members => "createSession.title.members",
        CreateStep.Group when IsEditingGroup => "privateChats.editGroup",
        CreateStep.Group => "createSession.title.group",
        CreateStep.Channel => "createSession.title.channel",
        _ => "privateChats.newChat"
    });

    /// <summary>There is a step before this one; the step the window opened at has none.</summary>
    public bool CanGoBack => Step != _options.Start;

    /// <summary>A click on a person is all it takes, so there is nothing to confirm.</summary>
    public bool HasSubmit => Step != CreateStep.Person;

    public string SubmitText => Step switch
    {
        CreateStep.Members when IsEditingGroup => Strings.Get("common.done"),
        CreateStep.Members => PickedMembers.Count == 0
            ? Strings.Get("createSession.next")
            : $"{Strings.Get("createSession.next")} · {PickedMembers.Count}",
        CreateStep.Group when IsEditingGroup => Strings.Get("common.save"),
        CreateStep.Group => Strings.Get("createSession.create.group"),
        _ => Strings.Get("createSession.create.channel")
    };

    public string BusyText => Strings.Get(IsEditingGroup ? "common.saving" : "createSession.creating");

    /// <summary>A failure that belongs to no single field, shown above the buttons.</summary>
    public string? GeneralError
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The server has not answered yet; the window stays until it does.</summary>
    public bool IsBusy
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public Interaction<RxVoid, RxVoid> CloseWindow { get; } = new();

    /// <summary>The button of the step: the next one, or creating and saving.</summary>
    public ReactiveCommand<RxVoid, RxVoid> SubmitCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> BackCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> CloseCommand { get; }

    public CreateSessionWindowVM(ICoordinatorSession coordinatorSession, CreateSessionOptions options,
        IAvatarService? avatars = null)
    {
        _coordinatorSession = coordinatorSession;
        _options = options;
        Strings.LanguageChanged += OnLanguageChanged;

        var idle = this.WatchProperty(nameof(IsBusy), vm => vm.IsBusy).Select(busy => !busy);
        InitializePeople(idle);
        InitializeGroup(avatars);
        InitializeChannel(idle);

        SubmitCommand = ReactiveCommand.CreateFromTask(SubmitAsync,
            this.WatchProperties(nameof(IsBusy), nameof(Step), nameof(PickedMembers), nameof(Name), nameof(ShownGroupName),
                nameof(Capacity), nameof(Description), nameof(SelectedType)).Select(vm => !vm.IsBusy && vm.CanSubmit));
        BackCommand = ReactiveCommand.Create(GoBack, idle);
        CloseCommand = ReactiveCommand.CreateFromTask(CloseAsync, idle);
        _disposables.Add(SubmitCommand);
        _disposables.Add(BackCommand);
        _disposables.Add(CloseCommand);

        Step = options.Start;
        RefreshPeople();
    }

    /// <summary>Loads what the window shows besides the contacts: the members of an edited group.</summary>
    public async Task LoadAsync()
    {
        await LoadGroupMembersAsync();
        if (!_disposed)
            await _people.LoadAsync();
    }

    private bool CanSubmit => Step switch
    {
        CreateStep.Members => PickedMembers.Count > 0,
        CreateStep.Group => CanSaveGroup,
        CreateStep.Channel => IsChannelValid,
        _ => false
    };

    private Task SubmitAsync()
    {
        switch (Step)
        {
            case CreateStep.Members:
                GoTo(CreateStep.Group);
                return Task.CompletedTask;
            case CreateStep.Group:
                return RunAsync(IsEditingGroup ? SaveGroupAsync : CreateGroupAsync);
            case CreateStep.Channel:
                return RunAsync(CreateChannelAsync);
            default:
                return Task.CompletedTask;
        }
    }

    /// <param name="action">Returns whether everything is done and the window may close.</param>
    private async Task RunAsync(Func<Task<bool>> action)
    {
        if (IsBusy)
            return;

        GeneralError = null;
        IsBusy = true;
        bool isDone;
        try
        {
            isDone = await action();
        }
        finally
        {
            IsBusy = false;
        }

        if (isDone && !_disposed)
            await CloseAsync();
    }

    private async Task CloseAsync() => await CloseWindow.Handle(RxVoid.Default);

    private void GoBack()
    {
        if (CanGoBack)
            GoTo(Step switch
            {
                CreateStep.Group => CreateStep.Members,
                CreateStep.Members when IsEditingGroup => CreateStep.Group,
                _ => CreateStep.Person
            });
    }

    private void GoTo(CreateStep step)
    {
        if (step == CreateStep.Person)
            PickedMembers.Clear();
        GeneralError = null;
        Step = step;
        SearchQuery = string.Empty;
        RefreshPeople();
    }

    private void RaiseStep()
    {
        this.RaisePropertyChanged(nameof(Step));
        this.RaisePropertyChanged(nameof(IsPeopleStep));
        this.RaisePropertyChanged(nameof(IsMembersStep));
        this.RaisePropertyChanged(nameof(IsGroupStep));
        this.RaisePropertyChanged(nameof(IsChannelStep));
        this.RaisePropertyChanged(nameof(CanGoBack));
        this.RaisePropertyChanged(nameof(HasSubmit));
        RaiseTexts();
    }

    private void RaiseTexts()
    {
        this.RaisePropertyChanged(nameof(DialogTitle));
        this.RaisePropertyChanged(nameof(SubmitText));
        this.RaisePropertyChanged(nameof(BusyText));
    }

    private void OnLanguageChanged()
    {
        _rows.UpdateTexts();
        RaiseTexts();
        RaisePeople();
        RaiseMembers();
    }

    public void Dispose()
    {
        _disposed = true;
        Strings.LanguageChanged -= OnLanguageChanged;
        _people.Changed -= RefreshPeople;
        _people.Dispose();
        AvatarPicker?.Dispose();
        _disposables.Dispose();
    }
}
