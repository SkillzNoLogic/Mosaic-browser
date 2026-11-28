using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Mosaic.Core.Gecko;
using Mosaic.Core.Productivity;
using Mosaic.Core.Tests.Gecko;

namespace Mosaic.Core.Tests.Productivity;

/// <summary>
/// The productivity parts of the shared agent (<c>Resources/gecko/agent.sys.mjs</c>) against the
/// Firefox named by <c>MOSAIC_GECKO_EXE</c> (the Windows CI runner's): the shortcut forwarding
/// table Mosaic computes, and Gecko's reader view. Headless, throwaway profile.
/// </summary>
public sealed class GeckoProductivityIntegrationTests : IDisposable
{
    private readonly TemporaryDirectory profile = new();
    private readonly List<GeckoEngine> engines = [];

    static GeckoProductivityIntegrationTests()
    {
        Environment.SetEnvironmentVariable("MOZ_APP_NO_DOCK", "1");
    }

    private static string AgentDirectory
    {
        get
        {
            for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            {
                var candidate = Path.Combine(folder.FullName, "Resources", "gecko");
                if (File.Exists(Path.Combine(candidate, "agent.sys.mjs"))) return candidate;
            }
            throw new DirectoryNotFoundException("Resources/gecko/agent.sys.mjs was not found above the test folder.");
        }
    }

    private GeckoEngine NewEngine()
    {
        var engine = new GeckoEngine(new GeckoEngineOptions
        {
            ProfileDirectory = profile.File("profile"),
            AgentDirectory = AgentDirectory,
            Runtime = GeckoRuntime.Locate()!,
            ExtraArguments = ["--headless"],
            PollInterval = TimeSpan.FromMilliseconds(50),
        });
        engines.Add(engine);
        return engine;
    }

    public void Dispose()
    {
        foreach (var engine in engines) engine.StopAndWait(TimeSpan.FromSeconds(5));
        profile.Dispose();
    }

    [GeckoFact]
    public async Task ShortcutsInTheForwardingTableArriveAsProductivityEvents()
    {
        // The table exactly as Mosaic computes it for the default Windows shortcuts.
        JsonArray table;
        using (var fixture = ProductivityTestSupport.Create())
        {
            table = new JsonArray(fixture.Model.Productivity.Shortcuts.GeckoForwardingPairs()
                .Select(pair => (JsonNode)new JsonArray(pair.Chord, pair.EventType)).ToArray());
        }
        var engine = NewEngine();
        var events = new List<string>();
        engine.SnapshotReceived += snapshot => { lock (events) events.AddRange(snapshot.Events); };
        await engine.StartAsync();
        Assert.Equal(table.Count, (await engine.CallAsync("setForwardedShortcuts", table))!.GetValue<int>());

        // Key presses as Windows delivers them to the chrome window (Ctrl is the accelerator off macOS).
        var script = """
            (() => {
              const win = Services.wm.getMostRecentWindow("navigator:browser");
              const mac = Services.appinfo.OS === "Darwin";
              const root = win.document.documentElement;
              const press = (key, { accel = false, shift = false, alt = false, code = "" } = {}) => {
                let arrived = false;
                const listener = () => { arrived = true; };
                root.addEventListener("keydown", listener, true);
                root.dispatchEvent(new win.KeyboardEvent("keydown", {
                  key, code, bubbles: true, cancelable: true,
                  metaKey: accel && mac, ctrlKey: accel && !mac, shiftKey: shift, altKey: alt,
                }));
                root.removeEventListener("keydown", listener, true);
                return !arrived;
              };
              const windows = Services.appinfo.OS === "WINNT";
              const tabs = win.gBrowser.tabs.length;
              return JSON.stringify({
                intercepted: {
                  palette: press("k", { accel: true }),
                  reload: press("F5"),
                  reader: press("F9"),
                  nextTab: press("Tab", { accel: true }),
                  previousTab: press("Tab", { accel: true, shift: true }),
                  back: press("ArrowLeft", { alt: true, code: "ArrowLeft" }),
                  lastTab: press("9", { accel: true }),
                  plainK: press("k"),
                  newTabBuiltIn: press("t", { accel: true }),
                  // Russian layout: the K key types "л"; on Windows the shortcut follows the Latin letter.
                  cyrillicK: windows ? press("\u043b", { accel: true, code: "KeyK" }) : null,
                },
                tabsOpened: win.gBrowser.tabs.length - tabs,
              });
            })()
            """;
        using var keyboard = await RdpClient.ConnectTcpAsync("127.0.0.1", engine.DebuggerPort!.Value);
        await keyboard.AttachToParentProcessAsync();
        var pressed = JsonNode.Parse((await keyboard.EvaluateAsync(script))!.GetValue<string>())!;
        var intercepted = pressed["intercepted"]!.AsObject().Where(e => e.Value is not null).ToDictionary(e => e.Key, e => e.Value!.GetValue<bool>());
        Assert.All(["palette", "reload", "reader", "nextTab", "previousTab", "back", "lastTab", "newTabBuiltIn"],
            key => Assert.True(intercepted[key], key));
        Assert.False(intercepted["plainK"]);
        Assert.Equal(0, pressed["tabsOpened"]!.GetValue<int>());

        string[] expected =
        [
            ShortcutManager.GeckoEventPrefix + ShortcutCommands.CommandPalette,
            ShortcutManager.GeckoEventPrefix + ShortcutCommands.Reload,
            ShortcutManager.GeckoEventPrefix + ShortcutCommands.ReaderView,
            ShortcutManager.GeckoEventPrefix + ShortcutCommands.NextTab,
            ShortcutManager.GeckoEventPrefix + ShortcutCommands.PreviousTab,
            ShortcutManager.GeckoEventPrefix + ShortcutCommands.Back,
            "tabs.select9",  // the agent's own (tabs area); the table leaves it alone
            "newTab",
            .. OperatingSystem.IsWindows() ? [ShortcutManager.GeckoEventPrefix + ShortcutCommands.CommandPalette] : Array.Empty<string>(),
        ];
        if (OperatingSystem.IsWindows()) Assert.True(intercepted["cyrillicK"]);
        await Eventually.TrueAsync(() => { lock (events) return events.Count >= expected.Length; }, because: "the shortcut events never arrived");
        lock (events) Assert.Equal(expected, events);
    }

    [GeckoFact]
    public async Task GeckosReaderViewJudgesTogglesAndKeepsMosaicsSettings()
    {
        using var server = new ArticleServer();
        var engine = NewEngine();
        GeckoSnapshot? latest = null;
        engine.SnapshotReceived += snapshot => latest = snapshot;
        await engine.StartAsync();

        var settings = new ReaderSettings { Font = ReaderFont.Serif, FontSize = 7, ContentWidth = 4, LineHeight = 6, Theme = ReaderTheme.Sepia };
        await engine.CallAsync("setReaderPrefs", settings.GeckoPreferences());
        var prefs = (JsonObject)(await engine.CallAsync("readerPrefs"))!;
        Assert.Equal(settings, new ReaderSettings().MergingGeckoPreferences(prefs));

        var id = (await engine.CallAsync("openTab", server.Url, true))!.GetValue<int>();
        await Eventually.TrueAsync(() => latest?.Tabs.Any(t => t.Id == id && !t.Loading && t.Url == server.Url) == true, 20, "the article never loaded");
        var judged = false;
        for (var attempt = 0; attempt < 100 && !judged; attempt++)
        {
            judged = (await engine.CallAsync("readerInfo", id))?["available"]?.GetValue<bool>() == true;
            if (!judged) await Task.Delay(200);
        }
        Assert.True(judged, "Gecko never judged the page to be an article");

        await engine.CallAsync("setReaderMode", id, true);
        await Eventually.TrueAsync(() => latest?.Tabs.Any(t => t.Id == id && t.Url.StartsWith(ReaderMode.GeckoReaderPrefix, StringComparison.Ordinal)) == true,
            20, "the tab never showed about:reader");
        var reading = latest!.Tabs.Single(t => t.Id == id);
        Assert.Equal(server.Url, ReaderMode.OriginalUrl(reading.Url));
        Assert.True((await engine.CallAsync("readerInfo", id))!["active"]!.GetValue<bool>());

        await engine.CallAsync("setReaderMode", id, false);
        await Eventually.TrueAsync(() => latest?.Tabs.Any(t => t.Id == id && t.Url == server.Url) == true, 20, "the tab never left reader view");
    }
}
