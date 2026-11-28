using Mosaic.Core.Browser;
using Mosaic.Core.Library;
using Mosaic.Core.Shell;

namespace Mosaic.Core.Productivity;

/// <summary>
/// The other areas' keyboard shortcuts, in the catalogue so they can be customised, are shown in
/// the palette and Settings, and work from Gecko pages: the tabs area's (<c>TabsShortcuts</c>), the
/// library's (<c>LibraryShortcuts</c>), the shell's window keys, Downloads and Fill Password. Each
/// runs the owning area's own method.
/// </summary>
/// <remarks>
/// Ids follow the macOS menu paths. While the productivity area's key handler is installed it
/// sees these keys first (the window's <c>KeyHandler</c>), so the areas' own handlers only act on
/// keys nobody has bound.
/// </remarks>
internal static class IntegrationShortcuts
{
    public const string Settings = "Mosaic/Settings…";
    public const string ShowSidebar = "View/Show Sidebar";
    public const string VerticalTabs = "View/Vertical Tabs";
    public const string Home = "History/Home";
    public const string ReopenClosedTab = "Tab/Reopen Closed Tab";
    public const string SearchTabs = "Tab/Search Tabs…";
    public const string NextWorkspace = "Tab/Next Workspace";
    public const string PreviousWorkspace = "Tab/Previous Workspace";
    public const string NewWorkspace = "Tab/New Workspace";
    public const string BookmarkPage = "Bookmarks/Bookmark This Page";
    public const string ShowBookmarks = "Bookmarks/Show All Bookmarks";
    public const string BookmarksBar = "Bookmarks/Show Bookmarks Bar";
    public const string ShowHistory = "History/Show All History";
    public const string Downloads = "Window/Downloads";
    public const string FillPassword = "Edit/Fill Password";
    public const string NewPrivateTab = "File/New Private Tab";
    public const string ClearBrowsingData = "History/Clear Browsing Data…";

    public static IEnumerable<(ShortcutCommand, Action<BrowserModel>, Func<BrowserModel, bool>?)> Commands()
    {
        const ShortcutModifiers ctrl = ShortcutModifiers.Control, alt = ShortcutModifiers.Alt;
        static bool HasPage(BrowserModel model) => model.SelectedTab is { IsStartPage: false };

        // Shell
        yield return (new(Settings, "Settings…", "Mosaic", KeyCombo.Ctrl(KeyCombo.OemComma)), model => model.ToggleSettings(), null);
        yield return (new(ShowSidebar, "Show Sidebar", "View", KeyCombo.CtrlShift('L')), model => model.ToggleSidebar(), null);
        yield return (new(VerticalTabs, "Vertical Tabs", "View", KeyCombo.CtrlShift(KeyCombo.OemComma)), model => model.ToggleVerticalTabs(), null);
        yield return (new(Home, "Home", "History", KeyCombo.Alt(KeyCombo.Home)), model => model.GoHome(), null);

        // Tabs
        yield return (new(ReopenClosedTab, "Reopen Closed Tab", "Tab", KeyCombo.CtrlShift('T')),
            model => model.ReopenClosedTab(), model => model.RecentlyClosedItems.Count > 0);
        yield return (new(SearchTabs, "Search Tabs…", "Tab", KeyCombo.CtrlShift('A')), model => model.HandleTabsEvent("tabs.search"), null);
        yield return (new(NextWorkspace, "Next Workspace", "Tab", new KeyCombo(KeyCombo.Right, ctrl | alt)),
            model => model.SelectAdjacentWorkspace(1), model => model.Workspaces.Count > 1);
        yield return (new(PreviousWorkspace, "Previous Workspace", "Tab", new KeyCombo(KeyCombo.Left, ctrl | alt)),
            model => model.SelectAdjacentWorkspace(-1), model => model.Workspaces.Count > 1);
        yield return (new(NewWorkspace, "New Workspace", "Tab", new KeyCombo('N', ctrl | alt)), model => model.CreateWorkspace(), null);

        // Privacy: Ctrl+Shift+N (Chrome and Edge), Ctrl+Shift+Delete.
        yield return (new(NewPrivateTab, "New Private Tab", "File", KeyCombo.CtrlShift('N')), model => model.NewPrivateTab(), null);
        yield return (new(ClearBrowsingData, "Clear Browsing Data…", "History", KeyCombo.CtrlShift(KeyCombo.Delete)),
            model => model.ShowClearBrowsingDataDialog(), null);

        // Library
        yield return (new(BookmarkPage, "Bookmark This Page", "Bookmarks", KeyCombo.Ctrl('D')),
            model => model.Library.HandleCommand("bookmarkPage"), HasPage);
        yield return (new(ShowBookmarks, "Show All Bookmarks", "Bookmarks", KeyCombo.CtrlShift('O')),
            model => model.OpenLibraryPage(LibraryPage.Bookmarks), null);
        yield return (new(BookmarksBar, "Show Bookmarks Bar", "Bookmarks", KeyCombo.CtrlShift('B')),
            model => model.Library.HandleCommand("toggleBookmarksBar"), null);
        yield return (new(ShowHistory, "Show All History", "History", KeyCombo.Ctrl('H')),
            model => model.OpenLibraryPage(LibraryPage.History), null);

        // Downloads and passwords
        yield return (new(Downloads, "Downloads", "Window", KeyCombo.Ctrl('J')), model => model.ShowDownloadsPage(), null);
        yield return (new(FillPassword, "Fill Password", "Edit", KeyCombo.Ctrl(KeyCombo.OemBackslash)),
            model => _ = model.Passwords.FillSelectedAsync(), HasPage);
    }
}
