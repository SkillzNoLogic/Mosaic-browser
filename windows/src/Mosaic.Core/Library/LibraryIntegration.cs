using System.Runtime.CompilerServices;
using Mosaic.Core.Browser;
using Mosaic.Core.Productivity;
using Mosaic.Core.Shell;

namespace Mosaic.Core.Library;

/// <summary>
/// Connects the library to the hooks other areas expose: the shell's address-field suggestions
/// (<see cref="AddressSuggestions"/>), the command palette (<see cref="PaletteRegistry"/>: library
/// pages and bookmark actions, plus bookmarks and history matching what is typed) and Speed Dial's
/// top sites (<see cref="ProductivityIntegration.TopSites"/>). Called once by the app's library mounts.
/// </summary>
public static class LibraryIntegration
{
    private static readonly ConditionalWeakTable<AddressSuggestion, LibrarySuggestion> rows = new();
    private static int registered;

    public static void Register()
    {
        if (Interlocked.Exchange(ref registered, 1) == 1) return;
        AddressSuggestions.Provider = Suggestions;
        AddressSuggestions.Open = Open;
        ProductivityIntegration.TopSites = (model, limit) => model.Library.TopSites(limit);
        PaletteRegistry.Register("library", PaletteActions);
        PaletteRegistry.RegisterSearch("library", PaletteSearch);
    }

    // ---- Address field ----

    /// <summary>The library's suggestion stream in the shell's row type.</summary>
    public static async IAsyncEnumerable<IReadOnlyList<AddressSuggestion>> Suggestions(
        BrowserModel model, string text, [EnumeratorCancellation] CancellationToken cancellation)
    {
        await foreach (var list in model.Library.SuggestionStream(text, cancellation))
        {
            yield return [.. list.Select(ToShell)];
        }
    }

    /// <summary>One library row as a shell row; opening it goes back through <see cref="BrowserLibrary.Open"/>.</summary>
    public static AddressSuggestion ToShell(LibrarySuggestion suggestion)
    {
        var kind = suggestion.Kind switch
        {
            SuggestionKind.Search => "search",
            SuggestionKind.OpenTab => "tab",
            SuggestionKind.Bookmark => "bookmark",
            _ => "history",
        };
        var row = new AddressSuggestion(suggestion.Title, suggestion.Url ?? suggestion.Value, kind,
            suggestion.Detail.Length > 0 ? suggestion.Detail : null);
        rows.AddOrUpdate(row, suggestion);
        return row;
    }

    public static void Open(BrowserModel model, AddressSuggestion row, bool inNewTab)
    {
        if (rows.TryGetValue(row, out var suggestion))
        {
            model.Library.Open(suggestion, inNewTab);
            return;
        }
        if (inNewTab) model.NewTab(row.Url);
        else model.Navigate(row.Url);
    }

    // ---- Command palette ----

    public static IEnumerable<PaletteAction> PaletteActions(BrowserModel model)
    {
        var library = model.Library;
        foreach (var (page, icon) in new[] { (LibraryPage.Bookmarks, "book"), (LibraryPage.History, "clock"), (LibraryPage.ReadingList, "eyeglasses") })
        {
            yield return new PaletteAction($"page.{page.Host()}", $"Open {page.Title()}", () => model.OpenLibraryPage(page))
            {
                Keywords = ["show", "library"], Icon = icon, Kind = PaletteKind.Page,
            };
        }
        yield return new PaletteAction("bookmarksBar.toggle", library.ShowsBookmarksBar ? "Hide Bookmarks Bar" : "Show Bookmarks Bar",
            () => library.ShowsBookmarksBar = !library.ShowsBookmarksBar) { Keywords = ["toolbar", "favourites", "favorites"], Icon = "menubar.rectangle" };
        yield return new PaletteAction("search.settings", "Search Settings", library.OpenSearchSettings)
        {
            Keywords = ["search engine", "keywords", "suggestions"], Icon = "magnifyingglass", Kind = PaletteKind.Setting,
        };
        if (model.SelectedTab is not { } tab || !LibraryUrl.IsRecordable(tab.Url)) yield break;
        var bookmarked = library.IsBookmarked(tab.Url);
        yield return new PaletteAction("bookmark.toggle", bookmarked ? "Remove Bookmark" : "Bookmark This Page",
            () => _ = library.ToggleBookmarkAsync(tab.Url, tab.Title))
        {
            Subtitle = tab.DisplayTitle, Keywords = ["star", "favourite", "favorite", "save"], Icon = bookmarked ? "star.slash" : "star",
        };
        if (!library.IsInReadingList(tab.Url))
        {
            yield return new PaletteAction("readingList.add", "Add Page to Reading List", () => _ = library.AddCurrentPageToReadingListAsync())
            {
                Subtitle = tab.DisplayTitle, Keywords = ["read later", "save"], Icon = "eyeglasses",
            };
        }
    }

    /// <summary>Bookmarks and history matching what is typed (open tabs and searches are the palette's own rows).</summary>
    public static IEnumerable<PaletteAction> PaletteSearch(BrowserModel model, string query)
    {
        var open = model.Tabs.Select(tab => tab.Url).ToHashSet(StringComparer.Ordinal);
        foreach (var suggestion in model.Library.Suggestions(query))
        {
            if (suggestion.Kind is SuggestionKind.Search or SuggestionKind.OpenTab || open.Contains(suggestion.Value)) continue;
            var bookmark = suggestion.Kind == SuggestionKind.Bookmark;
            var url = suggestion.Value;
            yield return new PaletteAction($"{(bookmark ? "bookmark" : "history")}:{url}", suggestion.Title.Length > 0 ? suggestion.Title : url,
                () => model.OpenFromLibrary(url))
            {
                Subtitle = url, Icon = bookmark ? "star" : "clock", Kind = bookmark ? PaletteKind.Bookmark : PaletteKind.History, Boost = bookmark ? 3 : 0,
            };
        }
    }
}
