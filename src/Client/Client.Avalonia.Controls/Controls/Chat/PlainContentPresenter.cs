using Avalonia.Controls.Presenters;

namespace Client.Avalonia.Controls.Chat;

/// <summary>
/// A content presenter that the global button styles do not reach. Those styles ("Button:pointerover /template/
/// ContentPresenter" and the like) give the presenter of every button an outline and a plate, and a selector by
/// type matches that exact type only. The buttons of the chat with templates of their own (ChatThemes) present
/// their content with this one, so their themes alone decide how they look.
/// </summary>
public sealed class PlainContentPresenter : ContentPresenter;
