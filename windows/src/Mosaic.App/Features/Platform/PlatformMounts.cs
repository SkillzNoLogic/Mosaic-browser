using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Mosaic.Core.Platform;
using Mosaic.Core.Shell;

namespace Mosaic.App.Features.Platform;

/// <summary>
/// Plugs the platform area into the app: the Engine, Extensions, Languages and About &amp; Updates
/// settings pages, the per-extension toolbar buttons (the shell's "extensionButtons" slot), the "Mozilla engine not installed" overlay,
/// and a start-up hook that activates the platform services (safe engine switching, languages for
/// Gecko, automation, the update schedule) and installs a downloaded update as the window closes.
/// Registration only stores delegates: nothing here runs before the first window is shown.
/// </summary>
internal static class PlatformMounts
{
    /// <summary>Mosaic's window, for file pickers and closing it for Restart to Update.</summary>
    internal static Window? Window { get; private set; }

    [ModuleInitializer]
    internal static void Register()
    {
        FeatureMounts.SettingsPages[SettingsCategory.Engine] = model => new EngineSettingsPage(model);
        FeatureMounts.SettingsPages[SettingsCategory.Extensions] = model => new ExtensionsSettingsPage(model);
        FeatureMounts.SettingsPages[SettingsCategory.Languages] = model => new LanguagesSettingsPage(model);
        FeatureMounts.SettingsPages[SettingsCategory.About] = model => new AboutSettingsPage(model);
        // The shell's Extensions component shows these, then its own manager button.
        FeatureMounts.Components["extensionButtons"] = model => new ExtensionToolbarButtons(model);
        FeatureMounts.Overlays.Add(("platform.geckoMissing", model => new GeckoMissingOverlay(model)));
        FeatureMounts.Startup.Add(("platform", Start));
    }

    private static void Start(Mosaic.Core.Browser.BrowserModel model, Window window)
    {
        Window = window;
        var platform = model.Platform;
        try
        {
            platform.Options = new PlatformOptions { SystemLanguages = SystemLanguages };
        }
        catch (InvalidOperationException)
        {
            // Another area touched the services first; the default (Windows' display language) applies.
        }
        model.ActivatePlatform();
        Mosaic.Core.Browser.AutomationRegistry.Register(ScrollCommandAsync);
        // The WebView2 environment is created (by the winui area, on the first Chromium tab) with
        // the list saved when Mosaic started: PlatformChromium.LanguageOptions().
        platform.Languages.ChromiumApplied = platform.Languages.ChromiumOptions?.Value;
        platform.Updater.QuitRequested += window.Close;
        window.Closed += (_, _) =>
        {
            // Hands a downloaded update to the helper, which finishes after Mosaic and its
            // engines' processes have exited.
            platform.Updater.InstallIfReady(model.Gecko.ProcessId is { } gecko ? [gecko] : []);
            // Never waits on the UI thread: an unsaved change (rarely any; saves start as soon as
            // something changes) is written on a foreground thread the runtime lets finish.
            platform.Store.SaveBeforeExit();
        };
    }

    /// <summary>
    /// <c>platformScroll &lt;0…1&gt;</c>: scrolls the platform settings page in view, so screenshots
    /// can show its lower sections (the counterpart of macOS's <c>previewScroll</c>).
    /// </summary>
    private static Task<Mosaic.Core.Browser.AutomationReply?> ScrollCommandAsync(Mosaic.Core.Browser.BrowserModel model, string command, string value, string? output)
    {
        if (command != "platformScroll") return Task.FromResult<Mosaic.Core.Browser.AutomationReply?>(null);
        if (!double.TryParse(value, global::System.Globalization.NumberStyles.Float, global::System.Globalization.CultureInfo.InvariantCulture, out var fraction))
        {
            return Task.FromResult<Mosaic.Core.Browser.AutomationReply?>(Mosaic.Core.Browser.AutomationRegistry.Error("Expected a fraction from 0 to 1."));
        }
        if (PlatformPage.Shown?.TryGetTarget(out var page) != true || page!.XamlRoot is null)
        {
            return Task.FromResult<Mosaic.Core.Browser.AutomationReply?>(Mosaic.Core.Browser.AutomationRegistry.Error("No platform settings page is shown."));
        }
        var done = new TaskCompletionSource<Mosaic.Core.Browser.AutomationReply?>();
        if (!page.DispatcherQueue.TryEnqueue(() =>
            {
                page.ScrollTo(fraction);
                done.SetResult(Mosaic.Core.Browser.AutomationRegistry.Ok());
            }))
        {
            done.SetResult(Mosaic.Core.Browser.AutomationRegistry.Error("The page is gone."));
        }
        return done.Task;
    }

    /// <summary>The user's languages from Settings › Time &amp; language, most preferred first.</summary>
    private static IReadOnlyList<string> SystemLanguages()
    {
        try
        {
            return [.. global::Windows.System.UserProfile.GlobalizationPreferences.Languages];
        }
        catch (Exception)
        {
            return [global::System.Globalization.CultureInfo.CurrentUICulture.Name];
        }
    }
}
