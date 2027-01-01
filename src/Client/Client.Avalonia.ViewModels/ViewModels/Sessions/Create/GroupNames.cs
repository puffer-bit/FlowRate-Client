using System.Collections.Generic;
using System.Linq;
using Client.Avalonia.Localization;
using Shared.Validation;

namespace Client.ViewModels.Sessions.Create;

/// <summary>The name a group gets when its owner types none: its first members, "Ann, Bob, Carl and 2 more".</summary>
public static class GroupNames
{
    private const int NamedMembers = 3;

    // Three long names and the number of the others still fit into the limit of the server
    private const int NameMaxLength = 12;

    public static string FromMembers(IReadOnlyCollection<string> names)
    {
        var shown = string.Join(", ", names.Take(NamedMembers).Select(Shorten));
        var text = names.Count <= NamedMembers
            ? shown
            : Strings.Format("privateChats.autoName", ("names", shown), ("count", names.Count - NamedMembers));
        return text.Length <= Limits.SessionNameMaxLength ? text : Cut(text, Limits.SessionNameMaxLength);
    }

    private static string Shorten(string name) => name.Length <= NameMaxLength ? name : Cut(name, NameMaxLength);

    // Doesn't leave half of an emoji at the end
    private static string Cut(string text, int length)
    {
        var end = length - 1;
        if (char.IsHighSurrogate(text[end - 1]))
            end--;
        return text[..end].TrimEnd() + "…";
    }
}
