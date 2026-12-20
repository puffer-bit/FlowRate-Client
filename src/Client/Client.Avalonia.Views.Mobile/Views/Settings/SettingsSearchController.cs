using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Client.Application.Settings.Search;
using Client.Avalonia.Controls.Settings;
using Client.ViewModels.Settings;

namespace Client.Mobile.Views.Settings;

/// <summary>
/// A settings page of the phone: the view model of the desktop tab it answers, and the key of its name.
/// </summary>
internal sealed record SettingsPageEntry(ISettingVM? Tab, SettingsPage Page, string TitleKey);

/// <summary>
/// The search of <see cref="SettingsView"/>: what is typed is looked up among the settings the pages
/// show, and the results take the place of the list of categories.
/// </summary>
internal sealed class SettingsSearchController
{
    private readonly IReadOnlyList<SettingsPageEntry> _pages;
    private readonly ItemsControl _results;
    private readonly Control _categories;
    private readonly Control _nothingFound;

    public SettingsSearchController(IReadOnlyList<SettingsPageEntry> pages, ItemsControl results,
        Control categories, Control nothingFound)
    {
        _pages = pages;
        _results = results;
        _categories = categories;
        _nothingFound = nothingFound;
    }

    /// <summary>Looks up <paramref name="query"/> and shows what was found; an empty one shows the categories.</summary>
    public void Search(string? query)
    {
        var isSearching = !string.IsNullOrWhiteSpace(query);
        IReadOnlyList<SettingSearchResultVM> results =
            isSearching ? SettingsSearch.Find(query, BuildIndex(), result => result.Entry) : [];

        _results.ItemsSource = results;
        _categories.IsVisible = !isSearching;
        _results.IsVisible = results.Count > 0;
        _nothingFound.IsVisible = isSearching && results.Count == 0;
    }

    /// <summary>The page a result is on; null when no page shows its tab.</summary>
    public SettingsPageEntry? PageOf(SettingSearchResultVM result) =>
        _pages.FirstOrDefault(entry => entry.Tab != null && ReferenceEquals(entry.Tab, result.Tab));

    // The settings the pages show, each with the page it is on. A tab of the desktop lists more
    // settings than its page has on Android, so only the ones a page marks with their key are searched.
    // Built on every search: the texts are the ones of the language at that moment
    private List<SettingSearchResultVM> BuildIndex()
    {
        var index = new List<SettingSearchResultVM>();

        foreach (var (tab, page, _) in _pages)
        {
            if (tab == null)
                continue;

            var shown = page.GetLogicalDescendants().OfType<Control>()
                .Select(SettingsPage.GetSearchKey)
                .ToHashSet();

            index.AddRange(tab.SearchEntries
                .Where(entry => shown.Contains(entry.Key))
                .Select(entry => new SettingSearchResultVM(tab, entry)));
        }

        return index;
    }
}
