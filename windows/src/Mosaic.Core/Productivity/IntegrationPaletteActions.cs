using Mosaic.Core.Browser;
using Mosaic.Core.Library;
using Mosaic.Core.Shell;

namespace Mosaic.Core.Productivity;

/// <summary>
/// Hooks for features other areas own, which the productivity area cannot reference while they
/// are being built in parallel. The owning area (or the integrator) sets them once at start-up;
/// until then the palette leaves the matching entries out.
/// </summary>
public static class ProductivityIntegration
{
    /// <summary>Opens Settings at a category, inside the window (the shell's <c>ShowSettings</c>).</summary>
    public static Action<BrowserModel, SettingsCategory>? OpenSettings { get; set; } = (model, category) => model.ShowSettings(category);

    /// <summary>Puts text on the clipboard (the app sets this; Core has no clipboard).</summary>
    public static Action<string>? CopyText { get; set; }

    /// <summary>
    /// The most visited sites, best first, for Speed Dial: at most the given number of (title,
    /// address) pairs, instantly (the library's in-memory index; empty until it has loaded).
    /// The library sets it; this default asks the library directly.
    /// </summary>
    public static Func<BrowserModel, int, IReadOnlyList<(string Title, string Url)>>? TopSites { get; set; } =
        (model, limit) => model.Library.TopSites(limit);

    /// <summary>Opens one of Mosaic's own pages (<c>mosaic://&lt;host&gt;</c>) the shell's way (reusing a New Tab page).</summary>
    public static Action<BrowserModel, string> OpenInternalPage { get; set; } = (model, host) => model.OpenInternalPage(host);

}

/// <summary>
/// Command-palette actions for features built by other areas (macOS:
/// <c>IntegrationPaletteActions.swift</c>). Every command another area adds to the shortcut
/// catalogue (<see cref="ShortcutCommands.Register"/>) is offered here automatically, with its
/// current shortcut, so a feature that has a shortcut is also in the palette without extra work.
/// Areas with richer palette entries register their own provider (<see cref="PaletteRegistry"/>).
/// </summary>
internal static class IntegrationPaletteActions
{
    /// <summary>Catalogue commands the built-in actions already offer (under their macOS palette ids).</summary>
    private static readonly HashSet<string> Covered =
    [
        ShortcutCommands.NewTab, ShortcutCommands.OpenLocation, ShortcutCommands.CloseTab, ShortcutCommands.Reload,
        ShortcutCommands.Stop, ShortcutCommands.ToggleEngine, ShortcutCommands.NextSearchEngine, ShortcutCommands.ToggleBlocker,
        ShortcutCommands.ReaderView, ShortcutCommands.Back, ShortcutCommands.Forward, ShortcutCommands.NextTab,
        ShortcutCommands.PreviousTab, ShortcutCommands.Extensions, ShortcutCommands.CommandPalette, ShortcutCommands.SelectLastTab,
        IntegrationShortcuts.Settings, IntegrationShortcuts.NewPrivateTab, IntegrationShortcuts.ClearBrowsingData,
        .. Enumerable.Range(1, 8).Select(ShortcutCommands.SelectTab),
    ];

    public static IEnumerable<PaletteAction> Actions(BrowserModel model)
    {
        var items = new List<PaletteAction>();
        var tab = model.SelectedTab;

        // Tabs area.
        if (tab is { IsStartPage: false })
        {
            items.Add(new PaletteAction("tabs.pin", tab.IsPinned ? "Unpin Tab" : "Pin Tab", () => model.TogglePin(tab))
            {
                Subtitle = tab.DisplayTitle, Keywords = ["pin", "keep"], Icon = tab.IsPinned ? "pin.slash" : "pin",
            });
            items.Add(new PaletteAction("tabs.mute", tab.IsMuted ? "Unmute Tab" : "Mute Tab", () => model.ToggleMute(tab))
            {
                Subtitle = tab.DisplayTitle, Keywords = ["sound", "audio", "silence"], Icon = tab.IsMuted ? "speaker.wave.2" : "speaker.slash",
            });
            items.Add(new PaletteAction("tab.duplicate", "Duplicate Tab", () => model.Duplicate(tab))
            {
                Keywords = ["copy", "clone"], Icon = "plus.square.on.square",
            });
        }
        foreach (var workspace in model.Workspaces)
        {
            if (ReferenceEquals(workspace, model.SelectedWorkspace)) continue;
            var id = workspace.Id;
            items.Add(new PaletteAction($"tabs.workspace.{id}", $"Switch to {workspace.Name}", () => model.SelectWorkspace(id))
            {
                Keywords = ["workspace", "space"], Icon = "square.grid.2x2",
            });
        }

        // Privacy area.
        items.Add(new PaletteAction("privacy.privateTab", "New Private Tab", () => model.NewPrivateTab())
        {
            Keywords = ["incognito", "inprivate", "private"], Icon = "eyeglasses",
            Shortcut = model.Productivity.Shortcuts.Combo(IntegrationShortcuts.NewPrivateTab),
        });
        items.Add(new PaletteAction("privacy.clear", "Clear Browsing Data…", model.ShowClearBrowsingDataDialog)
        {
            Keywords = ["history", "cookies", "cache", "delete"], Icon = "trash",
            Shortcut = model.Productivity.Shortcuts.Combo(IntegrationShortcuts.ClearBrowsingData),
        });

        // Shell.
        foreach (var preset in Enum.GetValues<MosaicPresetID>())
        {
            if (preset == model.Mosaics.ActivePreset) continue;
            var chosen = preset;
            items.Add(new PaletteAction($"shell.mosaic.{preset.Raw()}", $"Switch to {preset.Title()} Mosaic", () => model.ApplyMosaic(chosen))
            {
                Keywords = ["layout", "theme", "appearance", "mosaic"], Icon = "square.grid.2x2",
            });
        }

        items.AddRange(CatalogueActions(model));
        return items;
    }

    private static IEnumerable<PaletteAction> CatalogueActions(BrowserModel model)
    {
        var shortcuts = model.Productivity.Shortcuts;
        foreach (var command in shortcuts.Commands)
        {
            if (Covered.Contains(command.Id) || !ShortcutCommands.CanPerform(command.Id, model)) continue;
            var id = command.Id;
            yield return new PaletteAction($"command:{id}", command.Title, () => ShortcutCommands.Perform(id, model))
            {
                Keywords = [command.Group],
                Icon = "command",
                Shortcut = shortcuts.Combo(command),
            };
        }
    }
}
