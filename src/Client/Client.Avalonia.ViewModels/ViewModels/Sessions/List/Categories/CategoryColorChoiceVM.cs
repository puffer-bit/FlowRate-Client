using System;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.List;

/// <summary>
/// A color offered by the menu of a category.
/// </summary>
public sealed class CategoryColorChoiceVM : ReactiveObject
{
    public CategoryColor Color { get; }

    public bool IsSelected
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public ReactiveCommand<RxVoid, RxVoid> SelectCommand { get; }

    public CategoryColorChoiceVM(CategoryColor color, Action<CategoryColor> select)
    {
        Color = color;
        SelectCommand = ReactiveCommand.Create(() => select(color));
    }
}
