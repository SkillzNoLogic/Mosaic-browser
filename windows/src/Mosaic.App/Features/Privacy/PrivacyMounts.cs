using System.Runtime.CompilerServices;
using Mosaic.Core.Browser;
using Mosaic.Core.Privacy;
using Mosaic.Core.Shell;

namespace Mosaic.App.Features.Privacy;

/// <summary>
/// Plugs the privacy area into the app: Settings › Privacy &amp; Security, the "blocker" toolbar
/// component, the <c>privacy</c> key of automation's <c>dump</c>, and the start-up wiring of the
/// Chromium side (<see cref="ChromiumPrivacy"/>). Registration only stores delegates; nothing runs
/// before the window is up.
/// </summary>
internal static class PrivacyMounts
{
    /// <summary>The Chromium side, once started; the winui area's WebView2 hooks reach it through <see cref="ChromiumPrivacy"/>'s statics.</summary>
    internal static ChromiumPrivacy? Chromium { get; private set; }

    /// <summary>The window's model, once started.</summary>
    private static Mosaic.Core.Browser.BrowserModel? Model { get; set; }

    private static bool IsInPrivate(Microsoft.Web.WebView2.Core.CoreWebView2 core)
    {
        try
        {
            return core.Profile.IsInPrivateModeEnabled;
        }
        catch (global::System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }

    [ModuleInitializer]
    internal static void Register()
    {
        FeatureMounts.SettingsPages[SettingsCategory.Privacy] = model => new PrivacySettingsPage(model);
        FeatureMounts.Components["blocker"] = model => new BlockerButton(model);
        AutomationRegistry.Register(PrivacyPreview.HandleAsync);
        SitePermissionsSection.Source = SitePermissionsAdapter.IfAvailable();
        // The winui area's WebView2 events: DNS over HTTPS in the environment's arguments (after
        // the platform area's languages), and the privacy hooks on every tab's browser.
        Mosaic.App.Chromium.WebView2Engine.ConfigureEnvironment += options =>
            options.AdditionalBrowserArguments = ChromiumPrivacy.BrowserArguments(options.AdditionalBrowserArguments);
        Mosaic.App.Chromium.WebView2Engine.CoreCreated += core =>
        {
            // Every Chromium browser, however it was created (new tab, engine switch): the
            // blocker's V8 engine is built for the first one (its requests wait for it).
            Model?.Blocker.EnsureEngine();
            _ = ChromiumPrivacy.AttachAsync(core, IsInPrivate(core));
        };
        ShellBridge.Show = (model, category) => model.ShowSettings(category);
        ShellBridge.Dismiss = model => model.DismissSettings();
        FeatureMounts.Startup.Add(("privacy", (model, window) =>
        {
            Model = model;
            var handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
            Chromium = new ChromiumPrivacy(
                () => model.Privacy,
                () => model.Blocker.IsAvailable ? model.Blocker.Filter : null,
                () => handle,
                model.ChromiumAvailable);
            PrivacyAutomation.RegisterState();
            model.PrivacySettingsRequested += () => ShellBridge.ShowSettings(model, SettingsCategory.Privacy);
            model.StartPrivacy(Chromium);
        }));
    }
}
