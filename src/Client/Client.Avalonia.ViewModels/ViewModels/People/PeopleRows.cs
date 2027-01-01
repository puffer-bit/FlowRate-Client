using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace Client.ViewModels.People;

/// <summary>
/// The rows of a list of people, group titles among them. A change moves only the rows it concerns, so the list
/// keeps its place while somebody comes online.
/// </summary>
public sealed class PeopleRows
{
    private readonly Dictionary<string, PersonGroupVM> _groups = [];

    /// <summary><see cref="PersonGroupVM"/> and <see cref="PersonVM"/>.</summary>
    public ObservableCollection<object> Items { get; } = [];

    /// <summary>The first person in the list who can be picked.</summary>
    public PersonVM? FirstToPick => Items.OfType<PersonVM>().FirstOrDefault(person => person.CanPick);

    /// <param name="sections">The people by group; a null title puts them without one, an empty group is left out.</param>
    /// <param name="showsCounts">The titles tell how many people are under them.</param>
    public void Show(bool showsCounts, params (string? TitleKey, IReadOnlyList<PersonVM> People)[] sections)
    {
        var rows = new List<object>();
        foreach (var (titleKey, people) in sections)
        {
            if (people.Count == 0)
                continue;
            if (titleKey != null)
            {
                if (!_groups.TryGetValue(titleKey, out var group))
                    _groups[titleKey] = group = new PersonGroupVM(titleKey);
                group.Count = showsCounts ? people.Count : null;
                rows.Add(group);
            }

            rows.AddRange(people);
        }

        Sync(Items, rows);
    }

    public void UpdateTexts()
    {
        foreach (var row in Items)
            if (row is PersonGroupVM group)
                group.UpdateTexts();
            else
                ((PersonVM)row).RaiseAll();
    }

    /// <summary>Makes the items the same as the rows, touching only those that differ.</summary>
    internal static void Sync(ObservableCollection<object> items, IReadOnlyList<object> rows)
    {
        var wanted = rows.ToHashSet();
        for (var i = items.Count - 1; i >= 0; i--)
            if (!wanted.Contains(items[i]))
                items.RemoveAt(i);

        for (var i = 0; i < rows.Count; i++)
        {
            if (i < items.Count && ReferenceEquals(items[i], rows[i]))
                continue;
            var current = items.IndexOf(rows[i]);
            if (current >= 0)
                items.Move(current, i);
            else
                items.Insert(i, rows[i]);
        }
    }
}
