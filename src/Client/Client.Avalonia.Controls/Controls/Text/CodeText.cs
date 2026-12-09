using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace Client.Avalonia.Controls.Text;

/// <summary>
/// A text of the interface with parts of it marked as code, `like this`, as a parameter of the command line.
/// <c>text:CodeText.Source</c> takes the place of <see cref="TextBlock.Text"/>.
/// </summary>
public static class CodeText
{
    public static readonly AttachedProperty<string?> SourceProperty =
        AvaloniaProperty.RegisterAttached<TextBlock, string?>("Source", typeof(CodeText));

    private static readonly FontFamily Monospace =
        new("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, monospace");

    static CodeText() => SourceProperty.Changed.AddClassHandler<TextBlock>((block, e) =>
        Render(block, e.NewValue as string ?? ""));

    public static string? GetSource(TextBlock block) => block.GetValue(SourceProperty);
    public static void SetSource(TextBlock block, string? value) => block.SetValue(SourceProperty, value);

    private static void Render(TextBlock block, string text)
    {
        block.Inlines ??= new InlineCollection();
        block.Inlines.Clear();

        // The odd parts are the ones between two backticks; one without a pair stays as written
        var parts = text.Split('`');
        if (parts.Length % 2 == 0)
            parts = [text];

        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0)
                continue;

            var run = new Run(parts[i]);
            if (i % 2 == 1)
            {
                run.FontFamily = Monospace;
                run.Bind(TextElement.BackgroundProperty, new DynamicResourceExtension("KeycapBackgroundBrush"));
            }
            block.Inlines.Add(run);
        }
    }
}
