using System;
using System.Linq;
using Avalonia;
using Client.Application.Sessions.Hybrid;
using Client.Avalonia.Controls.Drawing;
using Client.Avalonia.Localization;
using Client.Core.Sessions.Hybrid;
using Client.Services;
using ReactiveUI;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// Drawing on the screen of one person: whether we may, our own line and everybody's for whoever shows them, and the
/// pencil in the bar over the picture. On our own screen the pencil lets the viewers draw instead. UI thread.
/// </summary>
public sealed class StreamDrawingVM : ReactiveObject, IDisposable
{
    private readonly int _currentUserId;
    private readonly bool _isSelf;
    private readonly StrokeWriter _writer;
    private readonly Action? _toggleViewers;
    private int? _strokeId;

    /// <param name="isSelf">The screen is ours, and we do not draw on it.</param>
    /// <param name="send">Sends what we draw. Called on any thread.</param>
    /// <param name="toggleViewers">Lets the viewers draw on our own screen, or stops them.</param>
    public StreamDrawingVM(int currentUserId, bool isSelf, Action<ScreenStrokePart> send, Action? toggleViewers = null)
    {
        _currentUserId = currentUserId;
        _isSelf = isSelf;
        _writer = new StrokeWriter(send);
        _toggleViewers = toggleViewers;
        ToggleCommand = ReactiveCommand.Create(Toggle,
            this.WatchProperty(nameof(IsForbidden), drawing => !drawing.IsForbidden));
    }

    /// <summary>The viewers of this screen may draw on it.</summary>
    public bool IsAllowed
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>We alone may not.</summary>
    public bool IsForbidden
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The pencil is in our hand: the mouse draws over the picture instead of its usual work.</summary>
    public bool IsPencilOn
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>There is something to do for the pencil.</summary>
    public bool HasButton
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public string ButtonIconKey => IsForbidden || _isSelf && !IsAllowed ? "CrossedPencilIcon" : "PencilIcon";

    public string ButtonHint => Strings.Get(_isSelf ? IsAllowed ? "hybrid.drawing.turnOff" : "hybrid.drawing.turnOn"
        : IsForbidden ? "hybrid.screen.drawing.forbidden"
        : IsPencilOn ? "hybrid.screen.drawing.stop" : "hybrid.screen.drawing.start");

    public ReactiveCommand<RxVoid, RxVoid> ToggleCommand { get; }

    /// <summary>Somebody drew, and whether that was us right here.</summary>
    public event Action<StrokePart, bool>? Drawn;

    /// <summary>The lines of one person have to go.</summary>
    public event Action<int>? AuthorRemoved;

    /// <summary>All the lines have to go.</summary>
    public event Action? Cleared;

    /// <summary>What the one who shares lets us do.</summary>
    public void SetAccess(bool isAllowed, bool isForbidden) => Apply(isAllowed, isForbidden, hasButton: isAllowed);

    /// <summary>What we let the viewers of our own screen do.</summary>
    /// <param name="canShow">Their lines can be shown over what we share.</param>
    public void SetOwn(bool canShow, bool isAllowed) => Apply(isAllowed, isForbidden: false, hasButton: canShow);

    /// <summary>Puts the pencil away, for the mouse to work as usual.</summary>
    public void PutPencilAway()
    {
        if (!IsPencilOn)
            return;

        End();
        IsPencilOn = false;
        RaiseButton();
    }

    /// <summary>Begins a line of ours.</summary>
    public void Begin()
    {
        if (IsPencilOn)
            _strokeId = _writer.Begin();
    }

    /// <param name="position">Where in the picture, from 0 to 1 in both directions.</param>
    public void Add(Point position)
    {
        if (_strokeId is { } strokeId)
            Show(_currentUserId, OwnName, new ScreenStrokePart(strokeId, [_writer.Add(position.X, position.Y)]), isOwn: true, isMark: false);
    }

    public void End()
    {
        _strokeId = null;
        _writer.End();
    }

    /// <summary>Points at one place.</summary>
    public void Mark(Point position)
    {
        if (!IsPencilOn)
            return;

        _strokeId = null;
        Show(_currentUserId, OwnName, _writer.Mark(position.X, position.Y), isOwn: true, isMark: true);
    }

    /// <summary>Our name over our own lines, as the others see it.</summary>
    public string OwnName { get; set; } = string.Empty;

    /// <summary>Shows what came from another person.</summary>
    public void Receive(int userId, string name, ScreenStrokePart part)
    {
        if (IsAllowed)
            // A line of the others never comes one point at a time, see StrokeWriter
            Show(userId, name, part, isOwn: false, isMark: part.Points.Count == 1);
    }

    public void RemoveAuthor(int userId) => AuthorRemoved?.Invoke(userId);

    public void UpdateTexts() => this.RaisePropertyChanged(nameof(ButtonHint));

    public void Dispose() => _writer.Dispose();

    private void Toggle()
    {
        if (_isSelf)
            _toggleViewers?.Invoke();
        else if (IsPencilOn)
            PutPencilAway();
        else if (IsAllowed && !IsForbidden)
        {
            IsPencilOn = true;
            RaiseButton();
        }
    }

    private void Apply(bool isAllowed, bool isForbidden, bool hasButton)
    {
        var isEnding = IsAllowed && !isAllowed;
        var isBanned = isForbidden && !IsForbidden;

        IsAllowed = isAllowed;
        IsForbidden = isForbidden;
        HasButton = hasButton;
        RaiseButton();

        if (!isAllowed || isForbidden)
            PutPencilAway();
        if (isEnding)
            Cleared?.Invoke();
        else if (isBanned)
            RemoveAuthor(_currentUserId);
    }

    private void RaiseButton()
    {
        this.RaisePropertyChanged(nameof(ButtonIconKey));
        this.RaisePropertyChanged(nameof(ButtonHint));
    }

    private void Show(int userId, string name, ScreenStrokePart part, bool isOwn, bool isMark) => Drawn?.Invoke(new StrokePart(
        part.StrokeId, userId, name, DrawingPalette.ColorOf(userId),
        part.Points.Select(point => new StrokePoint(new Point(point.X, point.Y), point.Time)).ToArray(), isMark), isOwn);
}
