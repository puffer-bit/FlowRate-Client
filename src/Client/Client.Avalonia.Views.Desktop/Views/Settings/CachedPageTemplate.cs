using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Metadata;

namespace Client.Views.Settings;

/// <summary>
/// Builds the view of a settings tab with the first of <see cref="Templates"/> that matches it, once:
/// a tab that is opened again gets the view it had, with its layout and scroll, instead of a new one.
/// The views live as long as their view models, which go with the settings window.
/// </summary>
public sealed class CachedPageTemplate : IDataTemplate
{
    private readonly ConditionalWeakTable<object, Control> _views = new();

    [Content]
    public List<IDataTemplate> Templates { get; } = new();

    public bool Match(object? data) => data != null && Find(data) != null;

    public Control? Build(object? data)
    {
        if (data == null)
            return null;

        if (_views.TryGetValue(data, out var view))
            return view;

        view = Find(data)?.Build(data);
        if (view != null)
            _views.AddOrUpdate(data, view);
        return view;
    }

    private IDataTemplate? Find(object data)
    {
        foreach (var template in Templates)
        {
            if (template.Match(data))
                return template;
        }

        return null;
    }
}
