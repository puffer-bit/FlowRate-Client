using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading.Tasks;
using Client.Avalonia.Localization;
using Client.Core.Sessions;
using ReactiveUI;
using Shared.Enums;
using Shared.Enums.WebRTC;
using Shared.Validation;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Create;

// A channel of the server: text or voice
public sealed partial class CreateSessionWindowVM
{
    private const int DefaultCapacity = 8;

    public SessionTypeOptionVM ChatOption { get; } = new(SessionType.Chat,
        Strings.Get("createSession.type.text"), Strings.Get("createSession.type.text.description"));

    public SessionTypeOptionVM HybridOption { get; } = new(SessionType.Hybrid,
        Strings.Get("createSession.type.voice"), Strings.Get("createSession.type.voice.description"), DefaultCapacity);

    public SessionTypeOptionVM SelectedType
    {
        get;
        private set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(IsChatSelected));
            CapacityError = IsChatSelected ? null : SessionRules.ValidateCapacity(Capacity);
        }
    }

    public bool IsChatSelected => SelectedType.Type == SessionType.Chat;

    public ReactiveCommand<SessionTypeOptionVM, RxVoid> SelectTypeCommand { get; private set; }

    public IReadOnlyList<CategoryChoice> Categories => _options.Categories;
    public bool HasCategories => Categories.Count > 1;

    public CategoryChoice? SelectedCategory
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The name of the channel.</summary>
    public string Name
    {
        get;
        set
        {
            var isChanged = field != value;
            this.RaiseAndSetIfChanged(ref field, value);
            if (!isChanged)
                return;
            // An empty form that was not touched is not a mistake, so there is no error until the first edit
            NameError = SessionRules.ValidateName(value);
            GeneralError = null;
        }
    } = string.Empty;

    /// <summary>Null while the number box is empty. Decimal because that is what the number box binds to.</summary>
    public decimal? Capacity
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            CapacityError = IsChatSelected ? null : SessionRules.ValidateCapacity(value);
        }
    } = DefaultCapacity;

    public string Description
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            DescriptionError = SessionRules.ValidateDescription(value);
        }
    } = string.Empty;

    public string? NameError { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public string? CapacityError { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public string? DescriptionError { get; private set => this.RaiseAndSetIfChanged(ref field, value); }

    public int DescriptionMaxLength => Limits.SessionDescriptionMaxLength;
    public int NameMaxLength => Limits.SessionNameMaxLength;
    public decimal CapacityMin => SessionRules.CapacityMin;
    public decimal CapacityMax => SessionRules.CapacityMax;
    public string CapacityHint => SessionRules.CapacityHint;

    private bool IsChannelValid => SessionRules.ValidateName(Name) == null
        && (IsChatSelected
            ? SessionRules.ValidateDescription(Description) == null
            : SessionRules.ValidateCapacity(Capacity) == null);

    [MemberNotNull(nameof(SelectTypeCommand), nameof(SelectedType))]
    private void InitializeChannel(IObservable<bool> idle)
    {
        SelectedType = ChatOption;
        ChatOption.IsSelected = true;
        SelectedCategory = Categories.FirstOrDefault(category => category.Id == _options.CategoryId)
            ?? Categories.FirstOrDefault();
        SelectTypeCommand = ReactiveCommand.Create<SessionTypeOptionVM>(SelectType, idle);
        _disposables.Add(SelectTypeCommand);
    }

    private void SelectType(SessionTypeOptionVM option)
    {
        SelectedType.IsSelected = false;
        option.IsSelected = true;
        SelectedType = option;
        GeneralError = null;
    }

    private async Task<bool> CreateChannelAsync()
    {
        NewSessionOptions options = IsChatSelected
            ? new NewChatSessionOptions(Description: string.IsNullOrWhiteSpace(Description) ? null : Description.Trim())
            : new NewHybridSessionOptions(WebRTCEngine.Mediasoup, (int)Capacity!.Value);

        var result = await _coordinatorSession.CreateSession(new NewSessionModel(Name.Trim(),
            _coordinatorSession.GetCurrentUser().Id, options, SelectedCategory?.Id ?? _options.CategoryId));

        switch (result)
        {
            case { IsSuccess: true }:
                return true;
            case { Error: ErrorCode.NameTaken }:
                NameError = Strings.Get("createSession.name.taken");
                break;
            case { Error: ErrorCode.InvalidValue }:
                GeneralError = Strings.Get("createSession.notAccepted");
                break;
            case { Error: ErrorCode.TimedOut }:
                GeneralError = Strings.Get("profile.name.timedOut");
                break;
            // The main window tells why; the form stays filled in for another try
            case { IsRejected: true }:
                break;
            default:
                GeneralError = Strings.Format("createSession.notCreated", ("reason", result));
                break;
        }

        return false;
    }
}
