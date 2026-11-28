using System.Text.Json.Nodes;

namespace Mosaic.App.Features.Tabs;

/// <summary>
/// Which of the tabs area's views are on screen and which popups are open, for the
/// <c>tabsViews</c> key of automation's <c>dump</c> (window screenshots alone cannot show
/// popups). Updated on the UI thread by the views themselves.
/// </summary>
internal static class TabsViewState
{
    public static int VerticalTabLists;
    public static int VerticalTabRows;
    public static int VerticalPinnedTiles;
    public static int VerticalGroupHeaders;
    public static int WorkspaceSwitchers;
    public static int WorkspaceButtons;
    public static int Overlays;
    public static bool SearchOpen;
    public static bool DuplicateNoticeOpen;
    public static bool CrashBannerOpen;
    public static int OverlaysCreated;
    public static int OverlayLoadedEvents;
    public static int VerticalTabListsCreated;
    public static string LastError = "";

    /// <summary>Records a failure in a tabs view instead of letting it reach WinUI's layout.</summary>
    public static void Fail(string where, Exception error)
    {
        LastError = $"{where}: {error.GetType().Name}: {error.Message}";
        global::System.Diagnostics.Trace.TraceError($"[Tabs] {LastError}");
    }

    public static JsonNode Json() => new JsonObject
    {
        ["verticalTabLists"] = VerticalTabLists,
        ["verticalTabRows"] = VerticalTabRows,
        ["verticalPinnedTiles"] = VerticalPinnedTiles,
        ["verticalGroupHeaders"] = VerticalGroupHeaders,
        ["workspaceSwitchers"] = WorkspaceSwitchers,
        ["workspaceButtons"] = WorkspaceButtons,
        ["overlays"] = Overlays,
        ["searchOpen"] = SearchOpen,
        ["duplicateNoticeOpen"] = DuplicateNoticeOpen,
        ["crashBannerOpen"] = CrashBannerOpen,
        ["overlaysCreated"] = OverlaysCreated,
        ["overlayLoadedEvents"] = OverlayLoadedEvents,
        ["verticalTabListsCreated"] = VerticalTabListsCreated,
        ["lastError"] = LastError,
    };
}
