using Mosaic.Core.Browser;
using Mosaic.Core.Library;
using Mosaic.Core.Productivity;
using Mosaic.Core.Shell;
using Mosaic.Core.Tests.Browser;

namespace Mosaic.Core.Tests.Library;

/// <summary>The hooks the library fills for the shell (address field), productivity (palette, Speed Dial).</summary>
public class LibraryIntegrationTests
{
    [Fact]
    public void AddressRowsOpenThroughTheLibrary() => TestLoop.Run(async () =>
    {
        using var fixture = new BrowserFixture();
        var model = fixture.Model;
        var open = fixture.OpenGeckoTab("https://open.test/");
        model.NewTab();
        var rows = new List<IReadOnlyList<AddressSuggestion>>();
        await foreach (var list in LibraryIntegration.Suggestions(model, "open.test", CancellationToken.None)) rows.Add(list);
        var tabRow = rows[^1].First(row => row.Kind == "tab");
        Assert.Equal("https://open.test/", tabRow.Url);
        LibraryIntegration.Open(model, tabRow, inNewTab: false);
        Assert.Same(open, model.SelectedTab);
        var search = model.Library.Suggestions("plain words").Select(LibraryIntegration.ToShell).First(row => row.Kind == "search");
        Assert.Equal("https://www.google.com/search?q=plain%20words", search.Url);
    });

    [Fact]
    public void TopSitesComeFromTheHistoryIndexWithoutWaiting() => TestLoop.Run(async () =>
    {
        using var fixture = new BrowserFixture();
        var library = fixture.Model.Library;
        await library.WhenLoaded;
        Assert.Empty(library.TopSites(8));
        await library.RecordVisitAsync("https://github.com/", "GitHub", typed: true);
        await library.RecordVisitAsync("https://github.com/apple", "Apple");
        await library.RecordVisitAsync("https://swift.org/", "");
        await fixture.Time.AdvanceAsync(TimeSpan.FromSeconds(2));
        await library.Idle();
        // The index is refreshed on the queue and applied on the UI loop a moment later.
        for (var attempt = 0; attempt < 500 && library.TopSites(8).Count < 2; attempt++) await Task.Delay(10);
        Assert.Equal([("GitHub", "https://github.com/"), ("swift.org", "https://swift.org/")], library.TopSites(8));
    });

    [Fact]
    public void PaletteActionsAndSearch() => TestLoop.Run(async () =>
    {
        using var fixture = new BrowserFixture();
        var model = fixture.Model;
        await model.Library.AddBookmarkAsync("https://docs.test/", "Docs");
        fixture.OpenGeckoTab("https://page.test/");
        var actions = LibraryIntegration.PaletteActions(model).ToList();
        Assert.Contains(actions, a => a.Id == "page.history");
        Assert.Contains(actions, a => a.Id == "bookmark.toggle" && a.Title == "Bookmark This Page");
        actions.First(a => a.Id == "page.bookmarks").Perform();
        Assert.Equal("mosaic://bookmarks", model.SelectedTab!.Url);
        actions.First(a => a.Id == "search.settings").Perform();
        Assert.Equal(SettingsCategory.Search, model.SettingsPage);

        var found = LibraryIntegration.PaletteSearch(model, "docs").ToList();
        var docs = Assert.Single(found);
        Assert.Equal(PaletteKind.Bookmark, docs.Kind);
        Assert.Equal("bookmark:https://docs.test/", docs.Id);
        // A page already open is the palette's own tab row, not a library row.
        Assert.Empty(LibraryIntegration.PaletteSearch(model, "page.test"));
    });
}
