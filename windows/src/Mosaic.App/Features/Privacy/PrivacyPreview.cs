using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Mosaic.App.AutomationSupport;
using Mosaic.Core.Browser;

namespace Mosaic.App.Features.Privacy;

/// <summary>
/// Automation only: <c>privacy.previewPane</c> shows the privacy area's views in a window of their
/// own and saves a screenshot, so they can be checked on CI whatever state the shell is in (the
/// counterpart of macOS's <c>privacy.previewPane</c>). value: PNG path; out: "settings" (default),
/// "clear" (the Clear Browsing Data dialog over the page) or "blocker" (the shield's flyout content).
/// </summary>
internal static class PrivacyPreview
{
    public static async Task<AutomationReply?> HandleAsync(BrowserModel model, string command, string value, string? output)
    {
        if (command != "privacy.previewPane") return null;
        if (value.Length == 0) return AutomationRegistry.Error("privacy.previewPane needs a PNG path as its value.");
        var kind = output ?? "settings";
        // The page opens the dialog itself when the model asks for it.
        model.ShowClearBrowsingData = kind == "clear";
        var page = new PrivacySettingsPage(model);
        UIElement content = kind == "blocker"
            ? new Border { Padding = new Thickness(16), Child = new BlockerPanel(model, () => { }) }
            : page;
        var window = new Window { Title = "Mosaic privacy preview", Content = new Grid
        {
            Background = PrivacyUi.Brush("SolidBackgroundFillColorBaseBrush", Windows.UI.Color.FromArgb(0xFF, 0xF3, 0xF3, 0xF3)),
            Children = { content },
        } };
        window.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(40, 40, kind == "blocker" ? 420 : 900, 700));
        if (window.AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = true;
        window.Activate();
        try
        {
            await Task.Delay(kind == "clear" ? 2500 : 1500);
            Capture(window, value);
            return AutomationRegistry.Ok();
        }
        finally
        {
            window.Close();
        }
    }

    private static void Capture(Window window, string path) =>
        WindowCapture.SaveScreenPng(WinRT.Interop.WindowNative.GetWindowHandle(window), path);
}
