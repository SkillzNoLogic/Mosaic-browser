using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Mosaic.Core.Browser;
using Mosaic.Core.Productivity;
using Mosaic.Core.Shell;
using Mosaic.Core.Tabs;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.System;

namespace Mosaic.App.Features.Tabs;

/// <summary>
/// Plugs the tabs area into the app: the Tabs &amp; Workspaces and Performance settings pages,
/// the "workspaces" layout component, the overlay (tab search, duplicate-tab notice, crash
/// recovery), the tabs commands in the shortcut table, and at startup the session restore and the automation
/// commands. Registering only stores delegates; the session is read after the window is up.
/// </summary>
internal static class TabsMounts
{
    [ModuleInitializer]
    internal static void Register()
    {
        FeatureMounts.SettingsPages[SettingsCategory.TabsAndWorkspaces] = model => new TabsSettingsPage(model);
        FeatureMounts.SettingsPages[SettingsCategory.Performance] = model => new PerformanceSettingsPage(model);
        FeatureMounts.Components["workspaces"] = model => new WorkspaceSwitcher(model);
        FeatureMounts.Components["verticalTabList"] = model => new VerticalTabList(model);
        FeatureMounts.Overlays.Add(("tabs", model => new TabsOverlay(model)));
        FeatureMounts.Startup.Add(("tabs", Start));
        RegisterShortcuts();
    }

    /// <summary>
    /// The tabs area's commands in the one shortcut table (productivity's
    /// <see cref="ShortcutCommands"/>): customisable in Settings › Shortcuts, listed in the
    /// command palette, and taken from Mosaic's own controls and from pages in both engines.
    /// "Select Tab n" are replaced so they count the current workspace's tabs, skipping
    /// collapsed groups. (Mute in Chromium is wired by the winui area: ChromiumAudioProvider.)
    /// </summary>
    private static void RegisterShortcuts()
    {
        const ShortcutModifiers CtrlAlt = ShortcutModifiers.Control | ShortcutModifiers.Alt;
        static bool HasTab(BrowserModel model) => model.SelectedTab is not null;
        ShortcutCommands.Register(new("History/Reopen Closed Tab", "Reopen Closed Tab", "History", KeyCombo.CtrlShift('T')), model => model.ReopenClosedTab());
        ShortcutCommands.Register(new("History/Reopen All Tabs from Last Session", "Reopen All Tabs from Last Session", "History"),
            model => model.RestorePreviousSession(), model => model.PreviousSession is not null);
        ShortcutCommands.Register(new("Tab/Search Tabs…", "Search Tabs…", "Tab", KeyCombo.CtrlShift('A')), model => model.ToggleTabSearch());
        for (var number = 1; number <= 8; number++)
        {
            var n = number;
            ShortcutCommands.Register(new(ShortcutCommands.SelectTab(n), $"Select Tab {n}", "Tab", KeyCombo.Ctrl('0' + n)),
                model => model.SelectTabNumber(n), model => model.NavigableTabs.Count >= n);
        }
        ShortcutCommands.Register(new(ShortcutCommands.SelectLastTab, "Select Last Tab", "Tab", KeyCombo.Ctrl('9')),
            model => model.SelectTabNumber(9), model => model.NavigableTabs.Count > 0);
        ShortcutCommands.Register(new("Tab/Pin Tab", "Pin or Unpin Tab", "Tab"), model => model.TogglePin(model.SelectedTab!), HasTab);
        ShortcutCommands.Register(new("Tab/Duplicate Tab", "Duplicate Tab", "Tab"), model => model.Duplicate(model.SelectedTab!), HasTab);
        ShortcutCommands.Register(new("Tab/Mute Tab", "Mute or Unmute Tab", "Tab"), model => model.ToggleMute(model.SelectedTab!), HasTab);
        ShortcutCommands.Register(new("Tab/Unload Tab", "Unload Tab", "Tab"), model => _ = model.UnloadTabAsync(model.SelectedTab!), HasTab);
        ShortcutCommands.Register(new("Tab/Unload Background Tabs", "Unload Background Tabs", "Tab"), model => _ = model.UnloadBackgroundTabsAsync());
        ShortcutCommands.Register(new("Tab/Add Tab to New Group", "Add Tab to New Group", "Tab"), model => model.CreateGroup([model.SelectedTab!]), HasTab);
        ShortcutCommands.Register(new("Tab/New Workspace", "New Workspace", "Tab", new KeyCombo('N', CtrlAlt)), model => model.CreateWorkspace());
        ShortcutCommands.Register(new("Tab/Next Workspace", "Next Workspace", "Tab", new KeyCombo(KeyCombo.Right, CtrlAlt)),
            model => model.SelectAdjacentWorkspace(1), model => model.Workspaces.Count > 1);
        ShortcutCommands.Register(new("Tab/Previous Workspace", "Previous Workspace", "Tab", new KeyCombo(KeyCombo.Left, CtrlAlt)),
            model => model.SelectAdjacentWorkspace(-1), model => model.Workspaces.Count > 1);
    }

    private static void Start(BrowserModel model, Window window)
    {
        TabsAutomation.Register();
        AutomationRegistry.RegisterState("tabsViews", _ => TabsViewState.Json());
        AutomationRegistry.Register((m, command, value, output) =>
            command == "renderTabsView" ? RenderAsync(m, window, value, output) : Task.FromResult<AutomationReply?>(null));
        _ = StartTabsAsync(model);
    }

    private static async Task StartTabsAsync(BrowserModel model)
    {
        try
        {
            await model.StartTabsAsync();
        }
        catch (Exception error)
        {
            // The session is a convenience; Mosaic runs without it.
            model.Notice = $"Your tabs could not be restored: {error.Message}";
        }
    }

    /// <summary>
    /// Automation <c>renderTabsView</c> (as on macOS): draws one of the area's views into a PNG at
    /// <paramref name="output"/>, so it can be checked before the shell places it. Names:
    /// tabSearch, verticalTabList, tabsSettings, performanceSettings, workspaces.
    /// </summary>
    private static async Task<AutomationReply?> RenderAsync(BrowserModel model, Window window, string name, string? output)
    {
        if (output is null) return AutomationRegistry.Error("renderTabsView needs \"out\": the PNG to write.");
        if (window.Content?.XamlRoot is not { } root) return AutomationRegistry.Error("The window has no content yet.");
        (FrameworkElement view, double width, double height) = name switch
        {
            "tabSearch" => ((FrameworkElement)new TabSearchPanel(model) { Margin = new Thickness(30) }, 640d, 560d),
            "verticalTabList" => (new VerticalTabList(model), 280d, 560d),
            "tabsSettings" => (new TabsSettingsPage(model), 760d, 900d),
            "performanceSettings" => (new PerformanceSettingsPage(model), 760d, 900d),
            "workspaces" => (new WorkspaceSwitcher(model) { Margin = new Thickness(12) }, 320d, 60d),
            _ => (null!, 0d, 0d),
        };
        if (view is null) return AutomationRegistry.Error($"Unknown view \"{name}\".");

        var host = new Grid
        {
            Width = width,
            Height = height,
            Background = TabsStyle.Resource("SolidBackgroundFillColorBaseBrush", Windows.UI.Color.FromArgb(0xFF, 0x20, 0x20, 0x20)),
            RequestedTheme = (window.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default,
        };
        host.Children.Add(view);
        var popup = new Popup { XamlRoot = root, Child = host };
        FeatureMounts.CoverPage("tabs.render", true);
        try
        {
            popup.IsOpen = true;
            // Let layout (and the views' Loaded handlers) run before drawing.
            await Task.Delay(400);
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(host);
            var pixels = (await bitmap.GetPixelsAsync()).ToArray();
            using var stream = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            var scale = root.RasterizationScale;
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96 * scale, 96 * scale, pixels);
            await encoder.FlushAsync();
            stream.Seek(0);
            var bytes = new byte[stream.Size];
            await stream.ReadAsync(bytes.AsBuffer(), (uint)stream.Size, InputStreamOptions.None);
            await File.WriteAllBytesAsync(output, bytes);
            return AutomationRegistry.Ok();
        }
        finally
        {
            popup.IsOpen = false;
            popup.Child = null;
            FeatureMounts.CoverPage("tabs.render", false);
        }
    }
}
