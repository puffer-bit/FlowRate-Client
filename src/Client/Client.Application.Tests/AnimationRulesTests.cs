using System.Xml.Linq;
using Xunit;

namespace Client.Application.Tests;

/// <summary>
/// Rules for everything endless that only draws, read from the sources: such work stops while no one can
/// see it (ShownState), and timers start only when asked to.
/// </summary>
public sealed class AnimationRulesTests
{
    [Fact]
    public void EndlessStyleAnimationsRunOnlyWhileShown()
    {
        var unguarded = new List<string>();

        foreach (var file in SourceFiles("*.axaml"))
        {
            var document = XDocument.Load(file, LoadOptions.SetLineInfo);

            foreach (var animation in document.Descendants().Where(element => element.Name.LocalName == "Animation"))
            {
                if (!string.Equals((string?)animation.Attribute("IterationCount"), "Infinite", StringComparison.OrdinalIgnoreCase))
                    continue;

                // A nested style adds its selector to the outer one, so :shown may be on any of them
                var isGuarded = animation.Ancestors()
                    .Where(element => element.Name.LocalName == "Style")
                    .Any(style => ((string?)style.Attribute("Selector"))?.Contains(":shown", StringComparison.Ordinal) == true);

                if (!isGuarded)
                    unguarded.Add($"{Relative(file)}:{((System.Xml.IXmlLineInfo)animation).LineNumber}");
            }
        }

        Assert.True(unguarded.Count == 0,
            "An endless animation keeps ticking on a hidden control and in a minimized window. Write its style for " +
            ":shown (anim:ShownState.Track=\"True\" on the control):\n" + string.Join("\n", unguarded));
    }

    [Fact]
    public void TimersAreNotStartedByTheirConstructor()
    {
        const string constructor = "new DispatcherTimer(";
        var started = new List<string>();

        foreach (var file in SourceFiles("*.cs"))
        {
            var text = File.ReadAllText(file);

            for (var index = text.IndexOf(constructor, StringComparison.Ordinal); index >= 0;
                 index = text.IndexOf(constructor, index + constructor.Length, StringComparison.Ordinal))
            {
                // The constructor with a handler (three or four arguments) starts the timer at once
                if (TopLevelCommas(text, index + constructor.Length) >= 2)
                    started.Add($"{Relative(file)}:{text.AsSpan(0, index).Count('\n') + 1}");
            }
        }

        Assert.True(started.Count == 0,
            "new DispatcherTimer(interval, priority, handler) starts the timer at once. Set Interval and Tick and " +
            "call Start where it has to run:\n" + string.Join("\n", started));
    }

    // Commas between the arguments that start at the given index, up to the closing parenthesis
    private static int TopLevelCommas(string text, int start)
    {
        var depth = 0;
        var commas = 0;

        for (var i = start; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '(' or '[' or '{':
                    depth++;
                    break;
                case ')' or ']' or '}' when depth == 0:
                    return commas;
                case ')' or ']' or '}':
                    depth--;
                    break;
                case ',' when depth == 0:
                    commas++;
                    break;
            }
        }

        return commas;
    }

    private static IEnumerable<string> SourceFiles(string pattern)
    {
        var separator = Path.DirectorySeparatorChar;

        return Directory.EnumerateFiles(SourceRoot, pattern, SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{separator}bin{separator}") && !file.Contains($"{separator}obj{separator}"))
            .Where(file => !file.EndsWith(nameof(AnimationRulesTests) + ".cs", StringComparison.Ordinal));
    }

    private static string Relative(string file) => Path.GetRelativePath(SourceRoot, file);

    private static readonly string SourceRoot = FindSourceRoot();

    private static string FindSourceRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "Client.Avalonia.Desktop")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException("The tests read the sources and have to run from the repository");
    }
}
