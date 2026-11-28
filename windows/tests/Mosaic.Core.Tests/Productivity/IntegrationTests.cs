using Mosaic.Core.Browser;
using Mosaic.Core.Productivity;
using Mosaic.Core.Tests.Browser;
using static Mosaic.Core.Tests.Productivity.ProductivityTestSupport;

namespace Mosaic.Core.Tests.Productivity;

/// <summary>The productivity area wired to the shell, tabs and library areas merged into win-next.</summary>
public class IntegrationTests
{
    [Fact]
    public void OtherAreasShortcutsAreInTheCatalogueAndRunTheirCommands() => TestLoop.Run(async () =>
    {
        using var fixture = Create();
        var model = fixture.Model;
        var shortcuts = model.Productivity.Shortcuts;
        await model.Productivity.StartAsync();

        // Shell: Ctrl+, opens Settings in the window.
        Assert.True(shortcuts.Perform(Key("ctrl+,")));
        Assert.True(model.IsSettingsOpen);
        Assert.True(shortcuts.Perform(Key("ctrl+,")));
        Assert.False(model.IsSettingsOpen);

        // Tabs: nothing to reopen yet, then Ctrl+Shift+T brings the closed tab back.
        Assert.False(shortcuts.Perform(Key("ctrl+shift+t")));
        var tab = fixture.OpenGeckoTab("https://example.com/");
        model.Close(tab);
        var count = model.Tabs.Count;
        Assert.True(shortcuts.Perform(Key("ctrl+shift+t")));
        Assert.Equal(count + 1, model.Tabs.Count);

        // Library: Ctrl+H opens Mosaic's history page.
        Assert.True(shortcuts.Perform(Key("ctrl+h")));
        Assert.Equal("mosaic://history", model.SelectedTab!.Url);

        var ids = shortcuts.Commands.Select(c => c.Id).ToList();
        foreach (var id in new[] { "Mosaic/Settings…", "View/Show Sidebar", "Tab/Reopen Closed Tab", "Tab/Search Tabs…", "Tab/New Workspace",
                     "Bookmarks/Bookmark This Page", "Bookmarks/Show Bookmarks Bar", "History/Show All History", "Window/Downloads", "Edit/Fill Password" })
        {
            Assert.Contains(id, ids);
        }
        Assert.Equal("Ctrl+\\", shortcuts.Combo("Edit/Fill Password")?.DisplayString);
    });

    [Fact]
    public void ADefaultMovedAwayIsSwallowedSoTheAreasOwnHandlerDoesNotAct() => TestLoop.Run(async () =>
    {
        using var fixture = Create();
        var shortcuts = fixture.Model.Productivity.Shortcuts;
        await fixture.Model.Productivity.StartAsync();
        Assert.False(shortcuts.IsReleasedDefault(Key("ctrl+d")));
        shortcuts.Assign(Key("ctrl+alt+shift+d"), shortcuts.Command("Bookmarks/Bookmark This Page")!);
        Assert.True(shortcuts.IsReleasedDefault(Key("ctrl+d")));
        Assert.False(shortcuts.IsReleasedDefault(Key("ctrl+alt+shift+q")));

        var table = shortcuts.GeckoForwardingPairs().ToDictionary(p => p.Chord, p => p.EventType);
        Assert.Equal("productivity.none", table["accel+d"]);
        Assert.Equal("productivity.shortcut:Bookmarks/Bookmark This Page", table["accel+alt+shift+d"]);

        shortcuts.IsSuspended = true;
        Assert.False(shortcuts.IsReleasedDefault(Key("ctrl+d")));
    });

    [Fact]
    public void TheAgentsOwnLibraryAndTabsChordsAreNotForwardedTwice() => TestLoop.Run(async () =>
    {
        using var fixture = Create();
        await fixture.Model.Productivity.StartAsync();
        var table = fixture.Model.Productivity.Shortcuts.GeckoForwardingPairs().ToDictionary(p => p.Chord, p => p.EventType);
        foreach (var chord in new[] { "accel+d", "accel+h", "accel+shift+o", "accel+shift+b", "accel+shift+t", "accel+shift+a", "accel+1", "accel+9" })
        {
            Assert.False(table.ContainsKey(chord), chord);
        }
        // Keys the agent does not know are forwarded.
        Assert.Equal("productivity.shortcut:Mosaic/Settings…", table["accel+,"]);
        Assert.Equal("productivity.shortcut:Edit/Fill Password", table["accel+\\"]);
    });

    [Fact]
    public void ThePaletteOffersTabsWorkspacesAndMosaics() => TestLoop.Run(async () =>
    {
        using var fixture = Create();
        var model = fixture.Model;
        await model.Productivity.StartAsync();
        fixture.OpenGeckoTab("https://example.com/");
        model.CreateWorkspace("Research", switchTo: false);
        var palette = model.Productivity.Palette;
        palette.Present();
        var ids = palette.Results.Select(a => a.Id).ToList();
        Assert.Contains("tabs.pin", ids);
        Assert.Contains("tabs.mute", ids);
        Assert.Contains(palette.Results, a => a.Title == "Switch to Research");
        Assert.Contains(palette.Results, a => a.Id.StartsWith("shell.mosaic.", StringComparison.Ordinal));

        palette.Query = "pin tab";
        palette.PerformSelection();
        Assert.True(model.SelectedTab!.IsPinned);
    });

    [Fact]
    public void SettingsCategoriesOpenTheShellsSettings() => TestLoop.Run(async () =>
    {
        using var fixture = Create();
        var model = fixture.Model;
        await model.Productivity.StartAsync();
        var palette = model.Productivity.Palette;
        palette.Present();
        palette.Query = "shortcuts settings";
        Assert.Equal("settings.shortcuts", palette.Results[0].Id);
        palette.PerformSelection();
        Assert.Equal(Mosaic.Core.Shell.SettingsCategory.Shortcuts, model.SettingsPage);
    });

    [Fact]
    public void LibraryBookmarksAppearInThePalette() => TestLoop.Run(async () =>
    {
        using var fixture = Create();
        var model = fixture.Model;
        await model.Productivity.StartAsync();
        await model.Library.ToggleBookmarkAsync("https://docs.example.org/guide", "Docs Guide");
        await Until(() => model.Library.IsBookmarked("https://docs.example.org/guide"));
        var palette = model.Productivity.Palette;
        palette.Present();
        palette.Query = "docs guide";
        var row = palette.Results.First(a => a.Kind == PaletteKind.Bookmark);
        Assert.Equal("bookmark:https://docs.example.org/guide", row.Id);
        Assert.Contains("mosaic.library", PaletteRegistry.ProviderIds);
    });
}

[Collection(ProductivityStatics.Name)]
public class SpeedDialTopSitesTests
{
    [Fact]
    public void TopSitesComeFromTheLibraryOffTheUiThread() => TestLoop.Run(async () =>
    {
        using var fixture = Create();
        var model = fixture.Model;
        var original = ProductivityIntegration.TopSites;
        ProductivityIntegration.TopSites = async (_, limit) =>
        {
            await Task.Yield();
            return [("Pinned", "https://pinned.example/"), ("Often", "https://often.example/"), ("Also", "https://also.example/")];
        };
        try
        {
            await model.Productivity.StartAsync();
            var dial = model.Productivity.SpeedDial;
            dial.Add("Pinned", "pinned.example");
            var changes = 0;
            dial.Changed += () => changes++;
            Assert.Empty(dial.Tiles().TopSites);
            await dial.RefreshTopSitesAsync();
            Assert.Equal(["Often", "Also"], dial.Tiles().TopSites.Select(s => s.Title));
            Assert.Equal(1, changes);
            await dial.RefreshTopSitesAsync();
            Assert.Equal(1, changes);  // unchanged: no redraw
        }
        finally
        {
            ProductivityIntegration.TopSites = original;
        }
    });
}
