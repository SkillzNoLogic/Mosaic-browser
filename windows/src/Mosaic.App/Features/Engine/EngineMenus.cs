using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Mosaic.App.Features.System;
using Mosaic.Core.Browser;
using Mosaic.Core.Engine;
using Mosaic.Core.Productivity;

namespace Mosaic.App.Features.Engine;

/// <summary>
/// Menus of the engine area: the Chromium page context menu (built from
/// <see cref="PageContextMenu"/>), the page commands for the shell's "menu" component, and the
/// keyboard shortcuts for them.
/// </summary>
public static class EngineMenus
{
    /// <summary>
    /// The page commands, for the shell's main menu ("menu" component): find, zoom, print, PDF,
    /// screenshots, Picture in Picture and developer tools. Rebuild each time the menu opens:
    /// the zoom item shows the page's zoom.
    /// </summary>
    public static IReadOnlyList<MenuFlyoutItemBase> PageCommands(BrowserModel model)
    {
        var pages = model.Pages;
        var onPage = pages.IsWebPage(model.SelectedTab);
        MenuFlyoutItem Item(string text, string icon, string? shortcut, Action action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = Icons.Make(icon), IsEnabled = onPage && enabled };
            if (shortcut is not null) item.KeyboardAcceleratorTextOverride = shortcut;
            item.Click += (_, _) => action();
            return item;
        }

        var zoom = new MenuFlyoutSubItem { Text = $"Zoom ({pages.ZoomLabel})", Icon = Icons.Make("plus.magnifyingglass"), IsEnabled = onPage };
        zoom.Items.Add(Item("Zoom In", "plus.magnifyingglass", "Ctrl+Plus", pages.ZoomIn, pages.CanZoomIn));
        zoom.Items.Add(Item("Zoom Out", "minus.magnifyingglass", "Ctrl+Minus", pages.ZoomOut, pages.CanZoomOut));
        zoom.Items.Add(Item("Actual Size", "1.magnifyingglass", "Ctrl+0", pages.ResetZoom, pages.CanResetZoom));

        var screenshot = new MenuFlyoutSubItem { Text = "Take Screenshot", Icon = Icons.Make("camera.viewfinder"), IsEnabled = onPage };
        screenshot.Items.Add(Item("Visible Area", "camera.viewfinder", "Ctrl+Shift+S", () => _ = pages.TakeScreenshotAsync(fullPage: false)));
        screenshot.Items.Add(Item("Full Page", "doc.viewfinder", null, () => _ = pages.TakeScreenshotAsync(fullPage: true)));
        screenshot.Items.Add(new MenuFlyoutSeparator());
        screenshot.Items.Add(Item("Save Visible Area As…", "square.and.arrow.down", null, () => _ = pages.TakeScreenshotAsync(false, ScreenshotTarget.Ask)));
        screenshot.Items.Add(Item("Save Full Page As…", "square.and.arrow.down", null, () => _ = pages.TakeScreenshotAsync(true, ScreenshotTarget.Ask)));
        screenshot.Items.Add(new MenuFlyoutSeparator());
        screenshot.Items.Add(Item("Copy Visible Area", "doc.on.doc", null, () => _ = pages.TakeScreenshotAsync(false, ScreenshotTarget.Clipboard)));
        screenshot.Items.Add(Item("Copy Full Page", "doc.on.doc", null, () => _ = pages.TakeScreenshotAsync(true, ScreenshotTarget.Clipboard)));

        return
        [
            Item("Find in Page…", "magnifyingglass", "Ctrl+F", pages.ShowFindBar),
            zoom,
            new MenuFlyoutSeparator(),
            Item("Print…", "printer", "Ctrl+P", () => pages.Print()),
            Item("Save Page as PDF…", "doc.richtext", null, () => _ = pages.ExportPdfAsync()),
            screenshot,
            new MenuFlyoutSeparator(),
            Item("Picture in Picture", "pip", null, () => _ = pages.TogglePictureInPictureAsync()),
            Item("Developer Tools", "chevron.left.forwardslash.chevron.right", "F12", () => pages.ToggleDevTools()),
        ];
    }

    /// <summary>
    /// The page commands in productivity's shortcut catalogue (Settings › Shortcuts can change
    /// them; its ShortcutManager makes them the window's accelerators and forwards them from
    /// Gecko pages). Ids follow the macOS menu items.
    /// </summary>
    internal static void RegisterShortcuts()
    {
        static bool OnPage(BrowserModel model) => model.Pages.IsWebPage(model.SelectedTab);
        void Add(string id, string title, string group, Action<PageFeatures> perform, Func<BrowserModel, bool>? can, params KeyCombo[] keys) =>
            ShortcutCommands.Register(new ShortcutCommand(id, title, group, keys), model => perform(model.Pages), can ?? OnPage);

        Add("Edit/Find…", "Find…", "Edit", pages => pages.ShowFindBar(), null, KeyCombo.Ctrl('F'));
        Add("Edit/Find Next", "Find Next", "Edit", pages => pages.FindNext(), null, KeyCombo.Plain(KeyCombo.FunctionKey(3)), KeyCombo.Ctrl('G'));
        Add("Edit/Find Previous", "Find Previous", "Edit", pages => pages.FindNext(backwards: true), null,
            new KeyCombo(KeyCombo.FunctionKey(3), ShortcutModifiers.Shift), KeyCombo.CtrlShift('G'));
        Add("View/Zoom In", "Zoom In", "View", pages => pages.ZoomIn(), model => model.Pages.CanZoomIn,
            KeyCombo.Ctrl(KeyCombo.OemPlus), KeyCombo.Ctrl(KeyCombo.Add));
        Add("View/Zoom Out", "Zoom Out", "View", pages => pages.ZoomOut(), model => model.Pages.CanZoomOut,
            KeyCombo.Ctrl(KeyCombo.OemMinus), KeyCombo.Ctrl(KeyCombo.Subtract));
        Add("View/Actual Size", "Actual Size", "View", pages => pages.ResetZoom(), model => model.Pages.CanResetZoom,
            KeyCombo.Ctrl('0'), KeyCombo.Ctrl(KeyCombo.NumPad0));
        Add("File/Print…", "Print…", "File", pages => pages.Print(), null, KeyCombo.Ctrl('P'));
        Add("File/Export as PDF…", "Export as PDF…", "File", pages => _ = pages.ExportPdfAsync(), null);
        Add("File/Take Screenshot", "Take Screenshot (Visible Area)", "File", pages => _ = pages.TakeScreenshotAsync(fullPage: false), null);
        Add("File/Take Full-Page Screenshot", "Take Screenshot (Full Page)", "File", pages => _ = pages.TakeScreenshotAsync(fullPage: true), null);
        Add("View/Picture in Picture", "Picture in Picture", "View", pages => _ = pages.TogglePictureInPictureAsync(), null);
        Add("View/Developer Tools", "Developer Tools", "View", pages => pages.ToggleDevTools(), null,
            KeyCombo.Plain(KeyCombo.FunctionKey(12)), KeyCombo.CtrlShift('I'));
    }
}
