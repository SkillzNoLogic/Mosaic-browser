using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Mosaic.Core.Browser;
using Xunit.Abstractions;

namespace Mosaic.Core.Tests.Productivity;

/// <summary>Runs only when <c>MOSAIC_APP_EXE</c> points at a published Mosaic.exe (Windows CI's end-to-end step).</summary>
public sealed class ProductivityAppFactAttribute : FactAttribute
{
    public ProductivityAppFactAttribute()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("MOSAIC_APP_EXE") is not { Length: > 0 } exe || !File.Exists(exe))
        {
            Skip = "Set MOSAIC_APP_EXE to a published Mosaic.exe (Windows) to run the productivity area's end-to-end checks.";
        }
    }
}

/// <summary>
/// Other areas' end-to-end tests drive their own Mosaic over the same automation pipe (and Mosaic
/// is single-instance): these run on their own, not alongside them.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProductivityEndToEnd
{
    public const string Name = "Productivity end to end";
}

/// <summary>
/// The productivity area in the running app (WinUI, WebView2, Gecko) through the automation pipe:
/// the command palette, customisable shortcuts (including real key presses), reader view in both
/// engines, Speed Dial on the New Tab page with its configured background, and the Shortcuts
/// settings page. Screenshots go to <c>windows\artifacts\smoke\productivity</c> on CI (uploaded
/// with the smoke test's output), else to the test's temporary folder.
/// <code>$env:MOSAIC_APP_EXE = 'windows\publish\win-x64\Mosaic.exe'; dotnet test windows/tests/Mosaic.Core.Tests --filter ProductivityEndToEnd</code>
/// </summary>
[Collection(ProductivityEndToEnd.Name)]
public sealed class ProductivityEndToEndTests(ITestOutputHelper output) : IDisposable
{
    private readonly string data = Path.Combine(Path.GetTempPath(), "mosaic-productivity-e2e-" + Guid.NewGuid().ToString("N")[..8]);
    private Process? app;

    private string Shots
    {
        get
        {
            var workspace = Environment.GetEnvironmentVariable("GITHUB_WORKSPACE");
            var folder = workspace is { Length: > 0 }
                ? Path.Combine(workspace, "windows", "artifacts", "smoke", "productivity", RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant())
                : Path.Combine(data, "shots");
            Directory.CreateDirectory(folder);
            return folder;
        }
    }

    public void Dispose()
    {
        try
        {
            if (app is { HasExited: false })
            {
                try { _ = Send("quit").Wait(TimeSpan.FromSeconds(5)); } catch (Exception) { }
                if (!app.WaitForExit(15_000)) app.Kill(entireProcessTree: true);
            }
        }
        finally
        {
            app?.Dispose();
            try { Directory.Delete(data, recursive: true); } catch (Exception) { /* Gecko may hold files briefly */ }
        }
    }

    // ---- The pipe ----

    private static async Task<JsonObject> Send(string command, string? value = null, string? outPath = null)
    {
        using var pipe = new NamedPipeClientStream(".", Automation.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(10_000);
        var request = new JsonObject { ["do"] = command };
        if (value is not null) request["value"] = value;
        if (outPath is not null) request["out"] = outPath;
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(request.ToJsonString() + "\n"));
        await pipe.FlushAsync();
        using var reader = new StreamReader(pipe, Encoding.UTF8);
        var line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60)) ?? "{}";
        return JsonNode.Parse(line)!.AsObject();
    }

    private async Task<JsonObject> Ok(string command, string? value = null, string? outPath = null)
    {
        var reply = await Send(command, value, outPath);
        output.WriteLine($"{command} {value} -> {Shorten(reply.ToJsonString())}");
        Assert.True(reply["ok"]?.GetValue<bool>() == true, $"{command} {value}: {reply.ToJsonString()}");
        return reply;
    }

    private static string Shorten(string text) => text.Length > 2500 ? text[..2500] + "…" : text;

    private static async Task<JsonObject> State() => (await Send("dump"))["state"]!.AsObject();

    private async Task<JsonObject> Until(Func<JsonObject, bool> condition, string what, double seconds = 60)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            JsonObject state;
            try { state = await State(); }
            catch (Exception error) when (error is IOException or TimeoutException or OperationCanceledException)
            {
                // The pipe is busy for a moment (another command, the app still starting).
                Assert.True(clock.Elapsed.TotalSeconds < seconds, $"Timed out waiting for {what}: {error.Message}");
                await Task.Delay(500);
                continue;
            }
            bool met;
            try { met = condition(state); }
            catch (Exception) { met = false; }
            if (met)
            {
                output.WriteLine($"ok: {what} ({clock.Elapsed.TotalSeconds:0.0} s)");
                return state;
            }
            if (clock.Elapsed.TotalSeconds > seconds)
            {
                Assert.Fail($"Timed out waiting for {what}: {Shorten(state["productivity"]?.ToJsonString() ?? "")} {Shorten(state["productivityUi"]?.ToJsonString() ?? "")}");
            }
            await Task.Delay(300);
        }
    }

    private async Task Screenshot(string name)
    {
        var path = Path.Combine(Shots, name + ".png");
        await Task.Delay(700);  // let the window draw what the state says (a popup closing, a page opening)
        await Ok("screenshot", path);
        output.WriteLine($"screenshot {path}");
    }

    private static JsonObject Productivity(JsonObject state) => state["productivity"]!.AsObject();

    private static JsonObject Ui(JsonObject state) => state["productivityUi"]!.AsObject();

    private static JsonObject? Selected(JsonObject state) =>
        state["tabs"]!.AsArray().OfType<JsonObject>().FirstOrDefault(tab => tab["selected"]?.GetValue<bool>() == true);

    private static int SelectedIndex(JsonObject state) =>
        state["tabs"]!.AsArray().OfType<JsonObject>().ToList().FindIndex(tab => tab["selected"]?.GetValue<bool>() == true);

    private static JsonObject ReaderOfSelected(JsonObject state) =>
        Productivity(state)["reader"]!["tabs"]!.AsArray()[SelectedIndex(state)]!.AsObject();

    private static bool Flag(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;

    private static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    private async Task StartAppAsync()
    {
        var exe = Environment.GetEnvironmentVariable("MOSAIC_APP_EXE")!;
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
        start.ArgumentList.Add(Automation.Flag);
        start.Environment["MOSAIC_DATA_DIR"] = data;
        app = Process.Start(start)!;
        var clock = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                if ((await Send("dump"))["ok"]?.GetValue<bool>() == true) break;
            }
            catch (Exception error) when (error is TimeoutException or IOException) { }
            Assert.False(app.HasExited, $"Mosaic exited with code {(app.HasExited ? app.ExitCode : 0)}");
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(90), "Mosaic's automation pipe never answered.");
            await Task.Delay(500);
        }
        await Until(s => Flag(Productivity(s)["started"]), "the productivity services to start");
    }

    // ---- The checks ----

    [ProductivityAppFact]
    public async Task PaletteShortcutsSpeedDialAndSettingsInTheRunningApp()
    {
        await StartAppAsync();
        var state = await State();
        output.WriteLine("productivityUi: " + Ui(state).ToJsonString());
        Assert.Equal("keyHandler", Text(Ui(state)["dispatch"]));

        // Speed Dial on the New Tab page, with the configured background.
        await Ok("speedDial", """{"op":"add","title":"Example","url":"example.com"}""");
        await Ok("speedDial", """{"op":"add","title":"Mozilla","url":"https://www.mozilla.org/"}""");
        await Ok("newTabBackground", "window");
        state = await Until(s => Flag(Ui(s)["speedDialOnStartPage"]) && Ui(s)["speedDialTiles"]!.GetValue<int>() >= 2,
            "Speed Dial to show its two pinned tiles on the start page");
        state = await Until(s => Flag(Ui(s)["newTabBackground"]), "the New Tab background to be painted behind Speed Dial");
        Assert.Equal(["Example", "Mozilla"], Productivity(state)["speedDial"]!["pinned"]!.AsArray().Select(s => Text(s!["title"])));
        await Screenshot("1-speed-dial");
        Assert.True(File.Exists(Path.Combine(data, "Productivity", "speed-dial.json")), "speed-dial.json was not written");

        // The command palette: over everything, covering Gecko, with results and shortcuts.
        await Ok("palette", "open");
        state = await Until(s => Flag(Productivity(s)["palette"]!["presented"]) && Flag(Ui(s)["paletteCovering"]), "the palette to open and cover the page");
        var query = await Ok("paletteQuery", "next search");
        Assert.Equal("search.next", Text(query["results"]![0]!["id"]));
        Assert.Equal("Ctrl+Shift+S", Text(query["results"]![0]!["shortcut"]));
        await Screenshot("2-palette");
        var engineBefore = Text(state["searchEngine"]);
        await Ok("palettePerform", "selection");
        state = await Until(s => !Flag(Productivity(s)["palette"]!["presented"]) && Text(s["searchEngine"]) != engineBefore,
            "the palette to close after switching the search engine");

        // Settings categories open the shell's Settings.
        await Ok("palette", "open");
        await Ok("paletteQuery", "shortcuts settings");
        await Ok("palettePerform", "settings.shortcuts");
        state = await Until(s => Text(s["settingsCategory"]) == "shortcuts", "Settings › Shortcuts & Gestures to open from the palette");
        await Screenshot("3-shortcuts-settings");

        // Customising: a conflict is refused, then taken; the key runs the new command; persisted.
        var refused = await Ok("setShortcut", "Tools/Command Palette…=ctrl+t");
        Assert.Equal("conflict: File/New Tab", Text(refused["result"]));
        var taken = await Ok("setShortcut", "Tools/Command Palette…=ctrl+t!");
        Assert.StartsWith("ok, replaced", Text(taken["result"]));
        state = await Until(s => Productivity(s)["accelerators"]!.AsArray().Any(b => Text(b![0]) == "Ctrl+T" && Text(b[1]) == "Tools/Command Palette…"),
            "Ctrl+T to be the palette's shortcut");
        await Ok("showShortcutsSettings");
        await Screenshot("4-shortcut-changed");
        Assert.True(File.Exists(Path.Combine(data, "Productivity", "shortcuts.json")), "shortcuts.json was not written");
        await Ok("performShortcut", "key:ctrl+t");
        await Until(s => Flag(Productivity(s)["palette"]!["presented"]), "Ctrl+T to open the palette now");
        await Ok("palette", "close");
        await Ok("resetShortcut", "all");
        await Until(s => Productivity(s)["accelerators"]!.AsArray().Any(b => Text(b![0]) == "Ctrl+T" && Text(b[1]) == "File/New Tab"),
            "Ctrl+T to be New Tab again");

        // Views the current shell does not place, drawn for the record.
        foreach (var view in new[] { "shortcutsSettings", "speedDial", "readerControls", "paletteView" })
        {
            var path = Path.Combine(Shots, $"view-{view}.png");
            await Ok("renderProductivityView", view, path);
            Assert.True(new FileInfo(path).Length > 1000, $"{path} is empty");
        }

        // A clean quit: the productivity services shut down with the window, no crash.
        try { await Send("quit"); } catch (Exception error) when (error is IOException or TimeoutException) { }
        Assert.True(app!.WaitForExit(30_000), "Mosaic was still running 30 s after quit");
        Assert.Equal(0, app.ExitCode);
        output.WriteLine("ok: quit cleanly (exit code 0)");
    }

    [ProductivityAppFact]
    public async Task ReaderViewInBothEnginesAndTheGeckoForwardingTable()
    {
        using var server = new ArticleServer();
        await StartAppAsync();
        // A Mosaic whose address field carries page buttons (Edge's): the reader button is in it.
        await Ok("mosaic", "edge");

        // Gecko: its own reader view, judged and toggled through the agent.
        await Ok("engine", "gecko");
        await Ok("navigate", server.Url);
        var state = await Until(s => Selected(s) is { } tab && Text(tab["engine"]) == "gecko" && !Flag(tab["loading"]) && Text(tab["title"]) == "A long article",
            "the article to load in Gecko", 120);
        state = await Until(s => Productivity(s)["geckoForwardingAccepted"]?.GetValue<int>() == Productivity(s)["geckoForwarding"]!.AsArray().Count,
            "the agent to hold Mosaic's whole forwarding table");
        // Gecko's own judgement ("this is an article") is reported, not required: the agent's
        // reader actor can show the page either way.
        try
        {
            state = await Until(s => Flag(ReaderOfSelected(s)["available"]), "Gecko to judge the page an article", 30);
        }
        catch (Exception error) when (error is Xunit.Sdk.XunitException)
        {
            output.WriteLine("note: Gecko did not report the page as an article; last probe: " + Text(ReaderOfSelected(await State())["probe"]));
        }
        // The toolbar's reader button (the shell places it in the address field) offers it.
        await Until(s => Ui(s)["readerButtons"]!.AsArray().Any(b => Flag(b!["visible"]) && Flag(b["enabled"])),
            "the address field's reader button to be shown and enabled for the article", 20);
        await Ok("reader", "on");
        state = await Until(s => Flag(ReaderOfSelected(s)["active"]) && Text(Selected(s)!["url"]).StartsWith("about:reader?", StringComparison.Ordinal),
            "Gecko's reader view to show");
        await Until(s => Ui(s)["readerButtons"]!.AsArray().Any(b => Flag(b!["on"])), "the reader button to show reader view is on", 20);
        await Ok("readerSettings", """{"theme":"sepia","fontSize":7}""");
        await Task.Delay(1500);
        await Screenshot("5-reader-gecko");
        // Straight from Gecko's reader view to Chromium: the tab moves as the article (qa run 46157144040).
        await Ok("engine", "chromium");
        state = await Until(s => Selected(s) is { } tab && Text(tab["engine"]) == "chromium" && Text(tab["url"]) == server.Url
            && !Flag(tab["loading"]) && Text(tab["title"]) == "A long article",
            "the tab to move from Gecko's reader view to Chromium with the article", 120);

        // Chromium: Readability 0.6.0 drawn over the page.
        state = await Until(s => Flag(ReaderOfSelected(s)["available"]), "Readability to judge the page an article");
        await Ok("reader", "on");
        state = await Until(s => Flag(ReaderOfSelected(s)["active"]), "the Chromium reader view to show");
        await Until(s => Ui(s)["readerButtons"]!.AsArray().Any(b => Flag(b!["on"])), "the reader button to show reader view is on (Chromium)", 20);
        Assert.Equal("sepia", Text(Productivity(state)["reader"]!["settings"]!["theme"]));
        await Task.Delay(1000);
        await Screenshot("6-reader-chromium");
        await Ok("reader", "off");
        await Until(s => !Flag(ReaderOfSelected(s)["active"]), "the Chromium reader view to close");

        // Quitting with a Chromium page selected (and reader view used) is clean too (qa run 46187155406).
        try { await Send("quit"); } catch (Exception error) when (error is IOException or TimeoutException) { }
        Assert.True(app!.WaitForExit(30_000), "Mosaic was still running 30 s after quit");
        Assert.Equal(0, app.ExitCode);
        output.WriteLine("ok: quit cleanly after reader view in Chromium (exit code 0)");
    }

    [ProductivityAppFact]
    public async Task RealKeyPressesReachTheShortcutsInMosaicAndInBothEngines()
    {
        Assert.True(OperatingSystem.IsWindows());
        using var server = new ArticleServer();
        await StartAppAsync();
        var window = app!.MainWindowHandle;
        for (var i = 0; i < 20 && window == 0; i++)
        {
            await Task.Delay(500);
            app.Refresh();
            window = app.MainWindowHandle;
        }
        Assert.NotEqual(0, window);

        // In Mosaic's own UI (the start page): Ctrl+K through the window's key handler.
        Keys.Front(window);
        await Task.Delay(500);
        Keys.Ctrl(0x4B);
        var state = await Until(s => Flag(Productivity(s)["palette"]!["presented"]), "a real Ctrl+K in Mosaic's UI to open the palette", 15);
        output.WriteLine("last key: " + Text(state["winui"]?["lastKey"]));
        await Ok("palette", "close");

        // In a Gecko page: the agent forwards Ctrl+K from the forwarding table.
        await Ok("engine", "gecko");
        await Ok("navigate", server.Url);
        await Until(s => Selected(s) is { } tab && Text(tab["engine"]) == "gecko" && !Flag(tab["loading"]) && Flag(s["geckoAttached"]), "the Gecko page", 120);
        await Until(s => Productivity(s)["geckoForwardingAccepted"]?.GetValue<int>() > 0, "the forwarding table in Gecko");
        Keys.Front(window);
        Keys.ClickCentre(window);
        await Task.Delay(700);
        Keys.Ctrl(0x4B);
        await Until(s => Flag(Productivity(s)["palette"]!["presented"]), "a real Ctrl+K in a Gecko page to open the palette", 15);
        await Ok("palette", "close");

        // In a Chromium page: WebView2's page script passes it on.
        await Ok("engine", "chromium");
        await Until(s => Selected(s) is { } tab && Text(tab["engine"]) == "chromium" && !Flag(tab["loading"]), "the Chromium page", 120);
        await Task.Delay(1000);
        Keys.Front(window);
        Keys.ClickCentre(window);
        await Task.Delay(700);
        Keys.Ctrl(0x4B);
        await Until(s => Flag(Productivity(s)["palette"]!["presented"]), "a real Ctrl+K in a Chromium page to open the palette", 15);
        await Screenshot("7-palette-from-chromium-key");
        await Ok("palette", "close");
    }

    // ---- Quitting: which state makes the app crash at quit (0xC000027B in qa's teardown)? ----

    private async Task QuitCleanly(string after)
    {
        try { await Send("quit"); } catch (Exception error) when (error is IOException or TimeoutException) { }
        Assert.True(app!.WaitForExit(30_000), "Mosaic was still running 30 s after quit");
        output.WriteLine($"exit code after {after}: {app.ExitCode} (0x{app.ExitCode:X8})");
        Assert.Equal(0, app.ExitCode);
    }

    [ProductivityAppFact]
    public async Task QuitsCleanlyWithAChromiumPageSelected()
    {
        using var server = new ArticleServer();
        await StartAppAsync();
        await Ok("engine", "chromium");
        await Ok("navigate", server.Url);
        await Until(s => Selected(s) is { } tab && Text(tab["engine"]) == "chromium" && !Flag(tab["loading"]) && Text(tab["title"]) == "A long article",
            "the article in Chromium", 120);
        await Task.Delay(1500);
        await QuitCleanly("a Chromium page, no reader view");
    }

    [ProductivityAppFact]
    public async Task QuitsCleanlyAfterReaderViewInChromium()
    {
        using var server = new ArticleServer();
        await StartAppAsync();
        await Ok("engine", "chromium");
        await Ok("navigate", server.Url);
        await Until(s => Selected(s) is { } tab && Text(tab["engine"]) == "chromium" && !Flag(tab["loading"]) && Text(tab["title"]) == "A long article",
            "the article in Chromium", 120);
        await Ok("reader", "on");
        await Until(s => Flag(ReaderOfSelected(s)["active"]), "the Chromium reader view");
        await Ok("reader", "off");
        await Until(s => !Flag(ReaderOfSelected(s)["active"]), "the Chromium reader view to close");
        await QuitCleanly("reader view in Chromium");
    }

    [ProductivityAppFact]
    public async Task QuitsCleanlyAfterReaderViewInGecko()
    {
        using var server = new ArticleServer();
        await StartAppAsync();
        await Ok("engine", "gecko");
        await Ok("navigate", server.Url);
        await Until(s => Selected(s) is { } tab && Text(tab["engine"]) == "gecko" && !Flag(tab["loading"]) && Text(tab["title"]) == "A long article",
            "the article in Gecko", 120);
        await Ok("reader", "on");
        await Until(s => Flag(ReaderOfSelected(s)["active"]), "Gecko's reader view");
        await Ok("reader", "off");
        await Until(s => !Flag(ReaderOfSelected(s)["active"]), "Gecko to leave reader view");
        await QuitCleanly("reader view in Gecko");
    }

    /// <summary>OS-level input (the runner has an interactive desktop).</summary>
    private static class Keys
    {
        [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);
        [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, uint data, nuint extra);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        private const uint KeyUp = 2, LeftDown = 2, LeftUp = 4;

        public static void Front(nint window)
        {
            // Windows lets a process that just "pressed" Alt hand the foreground on.
            keybd_event(0x12, 0, 0, 0);
            keybd_event(0x12, 0, KeyUp, 0);
            SetForegroundWindow(window);
        }

        /// <summary>Clicks the middle of the window's lower half: the page.</summary>
        public static void ClickCentre(nint window)
        {
            GetWindowRect(window, out var rect);
            SetCursorPos((rect.Left + rect.Right) / 2, rect.Top + (rect.Bottom - rect.Top) * 2 / 3);
            mouse_event(LeftDown, 0, 0, 0, 0);
            mouse_event(LeftUp, 0, 0, 0, 0);
        }

        public static void Ctrl(byte key)
        {
            keybd_event(0x11, 0, 0, 0);
            keybd_event(key, 0, 0, 0);
            keybd_event(key, 0, KeyUp, 0);
            keybd_event(0x11, 0, KeyUp, 0);
        }
    }
}
