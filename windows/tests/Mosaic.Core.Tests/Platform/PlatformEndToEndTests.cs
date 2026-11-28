using System.Diagnostics;
using System.IO.Compression;
using System.IO.Pipes;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Mosaic.Core.Browser;
using Mosaic.Core.Platform;

namespace Mosaic.Core.Tests.Platform;

/// <summary>
/// Runs on Windows against the published app named by <c>MOSAIC_APP_EXE</c> (the CI step
/// "End-to-end tests against the published app" sets it, on x64 and ARM64); skipped otherwise.
/// </summary>
internal sealed class PlatformEndToEndFactAttribute : FactAttribute
{
    public PlatformEndToEndFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Drives the Windows app.";
        else if (PlatformApp.Executable is null) Skip = "Set MOSAIC_APP_EXE to a published Mosaic.exe to drive the app end to end.";
    }
}

/// <summary>Only one Mosaic can own the automation pipe at a time: these never run beside other tests' apps.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PlatformEndToEndCollection
{
    public const string Name = "Platform end to end";
}

/// <summary>The real app through its automation pipe, with an isolated profile.</summary>
internal sealed class PlatformApp : IAsyncDisposable
{
    private readonly Dictionary<string, string> environment;
    private Process? process;

    public PlatformApp(string dataDirectory, Dictionary<string, string>? environment = null)
    {
        DataDirectory = dataDirectory;
        this.environment = environment ?? [];
    }

    public static string? Executable =>
        Environment.GetEnvironmentVariable("MOSAIC_APP_EXE") is { Length: > 0 } path && File.Exists(path) ? path : null;

    /// <summary>Where screenshots go: uploaded with the smoke test's artifacts on CI.</summary>
    public static string Artifacts
    {
        get
        {
            var workspace = Environment.GetEnvironmentVariable("GITHUB_WORKSPACE") ?? Path.GetTempPath();
            var architecture = MachineArchitectures.Process.Id();
            return Directory.CreateDirectory(Path.Combine(workspace, "windows", "artifacts", "smoke", $"platform-{architecture}")).FullName;
        }
    }

    public string DataDirectory { get; }

    public async Task StartAsync()
    {
        var start = new ProcessStartInfo(Executable!) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(Executable)! };
        start.ArgumentList.Add(Automation.Flag);
        start.Environment["MOSAIC_DATA_DIR"] = DataDirectory;
        foreach (var (name, value) in environment) start.Environment[name] = value;
        process = Process.Start(start)!;
        var clock = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                if ((await SendAsync("dump"))["ok"]?.GetValue<bool>() == true) return;
            }
            catch (Exception error) when (error is TimeoutException or IOException)
            {
            }
            Assert.False(process.HasExited, $"Mosaic exited with code {(process.HasExited ? process.ExitCode : 0)}.");
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(90), "Mosaic's automation pipe never answered.");
            await Task.Delay(500);
        }
    }

    public async Task<JsonObject> SendAsync(string command, string? value = null)
    {
        using var pipe = new NamedPipeClientStream(".", Automation.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(10_000);
        var request = new JsonObject { ["do"] = command };
        if (value is not null) request["value"] = value;
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(request.ToJsonString() + "\n"));
        await pipe.FlushAsync();
        using var reader = new StreamReader(pipe, Encoding.UTF8);
        var line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60)) ?? "{}";
        return JsonNode.Parse(line)!.AsObject();
    }

    public async Task OkAsync(string command, string? value = null)
    {
        var reply = await SendAsync(command, value);
        Assert.True(reply["ok"]?.GetValue<bool>() == true, $"{command} {value}: {reply.ToJsonString()}");
    }

    public async Task<JsonObject> StateAsync() => (await SendAsync("dump"))["state"]!.AsObject();

    public async Task<JsonObject> PlatformAsync() => (await StateAsync())["platform"]!.AsObject();

    /// <summary>Polls <c>dump</c> until <paramref name="condition"/> holds; fails with the last state otherwise.</summary>
    public async Task<JsonObject> UntilAsync(Func<JsonObject, bool> condition, string what, double seconds = 60)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var state = await StateAsync();
            try
            {
                if (condition(state)) return state;
            }
            catch (Exception error) when (error is NullReferenceException or InvalidOperationException or KeyNotFoundException)
            {
            }
            if (clock.Elapsed.TotalSeconds > seconds) Assert.Fail($"Timed out after {seconds:0} s waiting for {what}. State: {state.ToJsonString()}");
            await Task.Delay(300);
        }
    }

    /// <summary>A PNG of the window, kept as a CI artifact.</summary>
    public async Task<string> ScreenshotAsync(string name)
    {
        var path = Path.Combine(Artifacts, name + ".png");
        await OkAsync("screenshot", path);
        Assert.True(File.Exists(path) && new FileInfo(path).Length > 1000, $"No screenshot at {path}.");
        return path;
    }

    public static JsonObject SelectedTab(JsonObject state) =>
        state["tabs"]!.AsArray().OfType<JsonObject>().First(tab => tab["selected"]!.GetValue<bool>());

    public async ValueTask DisposeAsync()
    {
        if (process is null) return;
        if (!process.HasExited)
        {
            try { await SendAsync("quit").WaitAsync(TimeSpan.FromSeconds(10)); }
            catch (Exception) { }
            if (!process.WaitForExit(15_000)) process.Kill(entireProcessTree: true);
        }
        process.Dispose();
        process = null;
    }
}

/// <summary>
/// Every platform item in the running app on Windows: the four settings pages, site rules, safe
/// engine switching (and its failure path), languages in both engines, the in-app Gecko runtime
/// install and removal, and the updater refusing a release not signed with Mosaic's key.
/// </summary>
[Collection(PlatformEndToEndCollection.Name)]
public sealed class PlatformEndToEndTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("mz-e2e-").FullName;
    private readonly LocalReleaseFeed server = new();

    public PlatformEndToEndTests()
    {
        server.Html = request => request.Url!.AbsolutePath switch
        {
            "/page" => "<!doctype html><title>Platform test page</title><h1>Platform</h1>",
            "/other" => "<!doctype html><title>Other page</title><h1>Other</h1>",
            // The languages the engine asked for, as the page's title.
            "/lang" => $"<!doctype html><title>lang={WebUtility.HtmlEncode(request.Headers["Accept-Language"] ?? "")}</title>",
            _ => null,
        };
    }

    private string Page(string path) => $"http://127.0.0.1:{server.Port}{path}";

    public void Dispose()
    {
        server.Dispose();
        try { Directory.Delete(root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    [PlatformEndToEndFact]
    public async Task SettingsPagesRulesSafeSwitchingAndLanguages()
    {
        await using var app = new PlatformApp(Path.Combine(root, "data"));
        await app.StartAsync();

        var platform = await app.PlatformAsync();
        Assert.True(platform["safeSwitching"]!.GetValue<bool>(), "The app's start-up hook did not activate the platform area.");
        Assert.Equal("idle", platform["updater"]!["phase"]!.GetValue<string>());
        var geckoMissing = platform["runtime"]!["missing"]!.GetValue<bool>();
        if (geckoMissing)
        {
            // A runner without any Firefox: Mosaic starts in Chromium.
            Assert.Equal("chromium", (await app.StateAsync())["engine"]!.GetValue<string>());
        }

        // The four settings pages, shown inside the window.
        foreach (var page in new[] { "engine", "extensions", "languages", "about" })
        {
            await app.OkAsync("openSettings", page);
            await app.UntilAsync(state => state["settingsCategory"]!.GetValue<string>() == page, $"Settings › {page}");
            await Task.Delay(800);  // let the page lay out
            await app.ScreenshotAsync($"settings-{page}");
            await app.OkAsync("platformScroll", "1");
            await Task.Delay(400);
            await app.ScreenshotAsync($"settings-{page}-end");
        }
        await app.OkAsync("closeSettings");

        // A site rule: 127.0.0.1 always opens in Chromium, from a new tab and from the address bar.
        await app.OkAsync("ruleAdd", "127.0.0.1=chromium");
        Assert.Equal("127.0.0.1", (await app.PlatformAsync())["rules"]![0]!["domain"]!.GetValue<string>());
        await app.OkAsync("newTab", Page("/page"));
        await app.UntilAsync(state => PlatformApp.SelectedTab(state) is var tab && tab["engine"]!.GetValue<string>() == "chromium"
            && tab["title"]!.GetValue<string>() == "Platform test page", "the rule to open the page in Chromium");
        await app.OkAsync("ruleRemove", "127.0.0.1");
        Assert.Empty((await app.PlatformAsync())["rules"]!.AsArray());

        if (geckoMissing) return;

        // Languages: Gecko takes the list at once.
        // (The Chromium tab goes first; switching it would start a safe switch, not a new Gecko page.)
        await app.OkAsync("languages", "fr-CH,de");
        await app.OkAsync("closeTab");
        await app.OkAsync("engine", "gecko");
        await app.UntilAsync(state => PlatformApp.SelectedTab(state)["engine"]!.GetValue<string>() == "gecko", "a Mozilla tab in front");
        await app.OkAsync("navigate", Page("/lang"));
        await app.UntilAsync(state => PlatformApp.SelectedTab(state) is var tab && tab["engine"]!.GetValue<string>() == "gecko"
            && tab["title"]!.GetValue<string>().StartsWith("lang=fr-CH,de", StringComparison.Ordinal), "Gecko to send the new Accept-Language", 90);

        // Safe switching, Mozilla → Chromium: the page stays until Chromium has loaded it.
        await app.OkAsync("navigate", Page("/page"));
        await app.UntilAsync(state => PlatformApp.SelectedTab(state)["title"]!.GetValue<string>() == "Platform test page"
            && !PlatformApp.SelectedTab(state)["loading"]!.GetValue<bool>(), "the page in Gecko", 60);
        await app.OkAsync("engine", "chromium");
        var switched = await app.UntilAsync(state => state["platform"]!["lastSwitch"]!.GetValue<string>() is var s && (s == "committed to chromium" || s.StartsWith("failed", StringComparison.Ordinal)),
            "the switch to Chromium", 45);
        Assert.Equal("committed to chromium", switched["platform"]!["lastSwitch"]!.GetValue<string>());
        Assert.Equal("chromium", PlatformApp.SelectedTab(switched)["engine"]!.GetValue<string>());
        Assert.True(PlatformApp.SelectedTab(switched)["hasChromiumView"]!.GetValue<bool>());
        await app.ScreenshotAsync("switched-to-chromium");

        // And back to Mozilla.
        await app.OkAsync("engine", "gecko");
        var back = await app.UntilAsync(state => state["platform"]!["lastSwitch"]!.GetValue<string>() is var s && (s == "committed to gecko" || s.StartsWith("failed", StringComparison.Ordinal)),
            "the switch back to Gecko", 45);
        Assert.Equal("committed to gecko", back["platform"]!["lastSwitch"]!.GetValue<string>());
        Assert.True(PlatformApp.SelectedTab(back)["geckoId"]!.GetValue<int>() > 0);

        // Once more to Chromium, then a failing switch: the server is gone, so Gecko shows its
        // error page instead of the page, and the tab stays in Chromium with its page.
        await app.OkAsync("engine", "chromium");
        await app.UntilAsync(state => state["platform"]!["lastSwitch"]!.GetValue<string>() == "committed to chromium", "the second switch to Chromium", 45);
        server.Refuse = true;
        await app.OkAsync("engine", "gecko");
        var failed = await app.UntilAsync(state => state["platform"]!["lastSwitch"]!.GetValue<string>() is { } s
            && (s.StartsWith("failed", StringComparison.Ordinal) || s == "committed to gecko"), "the failing switch", 60);
        await app.ScreenshotAsync("failed-switch");
        var outcome = failed["platform"]!["lastSwitch"]!.GetValue<string>();
        Assert.True(outcome.StartsWith("failed: Mozilla could not load the page", StringComparison.Ordinal), $"Expected the switch to fail; got \"{outcome}\".");
        Assert.Equal("chromium", PlatformApp.SelectedTab(failed)["engine"]!.GetValue<string>());
        Assert.Equal("Platform test page", PlatformApp.SelectedTab(failed)["title"]!.GetValue<string>());
        Assert.Contains("The page stays in Chromium", failed["notice"]!.GetValue<string>());

        // The other way: Chromium reports the failed navigation, and the page stays in Mozilla.
        server.Refuse = false;
        await app.OkAsync("engine", "gecko");
        await app.UntilAsync(state => state["platform"]!["lastSwitch"]!.GetValue<string>() == "committed to gecko", "the switch back to Gecko", 45);
        server.Refuse = true;
        await app.OkAsync("engine", "chromium");
        var refused = await app.UntilAsync(state => state["platform"]!["lastSwitch"]!.GetValue<string>() is var s
            && (s.StartsWith("failed", StringComparison.Ordinal) || s == "committed to chromium"), "the failing switch to Chromium", 60);
        Assert.StartsWith("failed: Chromium could not load the page", refused["platform"]!["lastSwitch"]!.GetValue<string>());
        Assert.Equal("gecko", PlatformApp.SelectedTab(refused)["engine"]!.GetValue<string>());
        Assert.Contains("The page stays in Mozilla", refused["notice"]!.GetValue<string>());
    }

    [PlatformEndToEndFact]
    public async Task ExtensionsPagePermissionsAndToolbarButtonOpenThePopupAsAMozillaTab()
    {
        // A small extension with a popup, permissions and a content script, as a zip.
        var package = Path.Combine(root, "platform-test-extension.zip");
        using (var archive = ZipFile.Open(package, ZipArchiveMode.Create))
        {
            void Add(string name, string text)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(text);
            }
            Add("manifest.json", """
                {"manifest_version": 3, "name": "Platform Test", "version": "1.2.3", "description": "Mosaic's platform end-to-end test.",
                 "permissions": ["storage", "tabs"], "host_permissions": ["https://example.org/*"],
                 "action": {"default_popup": "popup.html", "default_title": "Platform Test"},
                 "content_scripts": [{"matches": ["https://example.com/*"], "js": ["content.js"]}]}
                """);
            Add("popup.html", "<!doctype html><title>Platform Test popup</title><p>Popup</p>");
            Add("content.js", "void 0;");
        }

        await using var app = new PlatformApp(Path.Combine(root, "data-extensions"));
        await app.StartAsync();
        if ((await app.PlatformAsync())["runtime"]!["missing"]!.GetValue<bool>()) return;  // needs Gecko

        await app.OkAsync("installFile", package);
        var installed = await app.UntilAsync(state => !state["extensionsBusy"]!.GetValue<bool>()
            && state["platform"]!["extensionToolbar"]!.AsArray().Count == 1, "the extension to install", 90);
        Assert.Equal("", installed["extensionError"]!.GetValue<string>());
        var id = installed["platform"]!["extensionToolbar"]![0]!["id"]!.GetValue<string>();
        var permissions = installed["platform"]!["extensionPermissions"]![id]!;
        Assert.Equal(["storage", "tabs"], permissions["apis"]!.AsArray().Select(node => node!.GetValue<string>()));
        Assert.Contains("https://example.org/*", permissions["sites"]!.AsArray().Select(node => node!.GetValue<string>()));
        Assert.False(permissions["allSites"]!.GetValue<bool>());

        await app.OkAsync("openSettings", "extensions");
        await Task.Delay(1000);
        await app.ScreenshotAsync("extensions-installed");
        // The Chrome Mosaic has the Extensions component in its toolbar: the extension's own
        // button sits beside the shell's manager button.
        await app.OkAsync("mosaic", "chrome");
        await app.OkAsync("closeSettings");
        await app.UntilAsync(state => state["settingsCategory"]!.GetValue<string>() == "", "settings to close");
        await Task.Delay(1500);
        await app.ScreenshotAsync("extension-toolbar-button");

        // The toolbar button opens the popup as a Mozilla tab.
        await app.OkAsync("extensionToolbar", "0");
        var popup = await app.UntilAsync(state => PlatformApp.SelectedTab(state) is var tab && tab["engine"]!.GetValue<string>() == "gecko"
            && tab["url"]!.GetValue<string>().StartsWith("moz-extension://", StringComparison.Ordinal), "the popup in a Mozilla tab", 90);
        Assert.EndsWith("/popup.html", PlatformApp.SelectedTab(popup)["url"]!.GetValue<string>());
        await app.ScreenshotAsync("extension-popup-tab");
    }

    [PlatformEndToEndFact]
    public async Task ChromiumUsesTheLanguagesAfterARestart()
    {
        var data = Path.Combine(root, "data-lang");
        await using (var first = new PlatformApp(data))
        {
            await first.StartAsync();
            await first.OkAsync("languages", "ja,en-GB");
            var platform = await first.PlatformAsync();
            Assert.True(platform["chromiumNeedsRestart"]!.GetValue<bool>());
            await first.OkAsync("openSettings", "languages");
            await Task.Delay(800);
            await first.ScreenshotAsync("languages-restart-needed");
        }

        await using var second = new PlatformApp(data);
        await second.StartAsync();
        var after = await second.PlatformAsync();
        Assert.Equal("ja,en-GB", after["chromiumAcceptLanguages"]!.GetValue<string>());
        Assert.False(after["chromiumNeedsRestart"]!.GetValue<bool>());
        await second.OkAsync("engine", "chromium");
        await second.OkAsync("newTab", Page("/lang"));
        await second.UntilAsync(state => PlatformApp.SelectedTab(state)["title"]!.GetValue<string>().StartsWith("lang=ja,en-GB", StringComparison.Ordinal),
            "WebView2 to send the saved Accept-Language", 60);
    }

    [PlatformEndToEndFact]
    public async Task InstallsAndRemovesTheGeckoRuntimeFromInsideTheApp()
    {
        await using var app = new PlatformApp(Path.Combine(root, "data-runtime"));
        await app.StartAsync();
        var managed = (await app.PlatformAsync())["runtime"]!["managedPath"]!.GetValue<string>();
        Assert.StartsWith(Path.Combine(root, "data-runtime"), managed, StringComparison.OrdinalIgnoreCase);

        await app.OkAsync("openSettings", "engine");
        await app.OkAsync("runtimeInstall");
        await app.UntilAsync(state => state["platform"]!["runtime"]!["phase"]!.GetValue<string>() is "downloading" or "verifying" or "installing" or "finished" or "failed",
            "the install to start", 30);
        await Task.Delay(1500);
        await app.OkAsync("platformScroll", "0.5");
        await app.ScreenshotAsync("runtime-installing");
        var done = await app.UntilAsync(state => state["platform"]!["runtime"]!["phase"]!.GetValue<string>() is "finished" or "failed" or "cancelled",
            "the install to finish", 300);
        var runtime = done["platform"]!["runtime"]!;
        Assert.True(runtime["phase"]!.GetValue<string>() == "finished", runtime.ToJsonString());
        Assert.NotEqual("", runtime["installedVersion"]!.GetValue<string>());
        Assert.False(runtime["missing"]!.GetValue<bool>());
        Assert.True(File.Exists(Path.Combine(managed, "firefox.exe")));
        Assert.True(File.Exists(Path.Combine(managed, "distribution", "policies.json")));
        Assert.False(Directory.Exists(Path.Combine(Path.GetDirectoryName(managed)!, ".staging")));
        await Task.Delay(500);
        await app.OkAsync("platformScroll", "0.5");
        await app.ScreenshotAsync("runtime-installed");

        // A Mozilla tab now runs on the private copy.
        await app.OkAsync("closeSettings");
        await app.OkAsync("engine", "gecko");
        await app.OkAsync("newTab", Page("/page"));
        var running = await app.UntilAsync(state => state["platform"]!["runtime"]!["inUse"]!.GetValue<string>().Length > 0
            && state["geckoStatus"]!.GetValue<string>() == "running" && PlatformApp.SelectedTab(state)["title"]!.GetValue<string>() == "Platform test page",
            "the page in the newly installed engine", 120);
        Assert.Equal(Path.Combine(managed, "firefox.exe"), running["platform"]!["runtime"]!["inUse"]!.GetValue<string>(), ignoreCase: true);

        await app.OkAsync("runtimeCheck");
        var checkedState = await app.UntilAsync(state => state["platform"]!["runtime"]!["latest"]!.GetValue<string>().Length > 0, "Mozilla's version check", 60);
        Assert.False(checkedState["platform"]!["runtime"]!["updateAvailable"]!.GetValue<bool>(), checkedState["platform"]!["runtime"]!.ToJsonString());

        // Removal stops the engine, deletes the copy and keeps the profile.
        await app.OkAsync("runtimeRemove");
        var removed = await app.UntilAsync(state => state["platform"]!["runtime"]!["installedVersion"]!.GetValue<string>() == "", "the removal", 60);
        Assert.Contains("removed", removed["platform"]!["runtime"]!["message"]!.GetValue<string>());
        Assert.False(Directory.Exists(managed));
        Assert.True(Directory.Exists(Path.Combine(root, "data-runtime", "Gecko", "Profile")), "The Mozilla profile must be kept.");
    }

    [PlatformEndToEndFact]
    public async Task TheAppRefusesAnUpdateNotSignedWithMosaicsKey()
    {
        // A release "99.0.0" whose zip is signed with a throwaway key, served as MOSAIC_UPDATE_API.
        var version = SoftwareVersion.Parse("99.0.0")!;
        var name = UpdatePackage.ZipName(version, MachineArchitectures.Process);
        using var zipStream = new MemoryStream();
        using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var entry = new StreamWriter(archive.CreateEntry("Mosaic.exe").Open());
            entry.Write("not really Mosaic");
        }
        var zip = zipStream.ToArray();
        server.Add(name, zip);
        server.Add(name + ".sig", Encoding.UTF8.GetBytes(new TestSigningKey().Sign(zip)));
        server.Publish("v99.0.0");

        await using var app = new PlatformApp(Path.Combine(root, "data-update"), new() { [ReleaseCheck.FeedVariable] = server.LatestUrl });
        await app.StartAsync();
        Assert.Equal(server.LatestUrl, (await app.PlatformAsync())["updates"]!["feed"]!.GetValue<string>());

        await app.OkAsync("updateCheck");
        await app.UntilAsync(state => state["platform"]!["updates"]!["outcomeKind"]!.GetValue<string>() == "available", "the check to find 99.0.0", 30);
        await app.OkAsync("openSettings", "about");
        await Task.Delay(800);
        await app.ScreenshotAsync("update-available");

        await app.OkAsync("updateDownload");
        var refused = await app.UntilAsync(state => state["platform"]!["updater"]!["phase"]!.GetValue<string>() is "failed" or "ready", "the download to be judged", 60);
        var updater = refused["platform"]!["updater"]!;
        Assert.True(updater["phase"]!.GetValue<string>() == "failed", updater.ToJsonString());
        Assert.Contains("not signed with Mosaic’s release key", updater["detail"]!.GetValue<string>());
        Assert.Equal("", updater["staged"]!.GetValue<string>());
        Assert.Contains($"/files/{name}.sig", server.Requests);
        await Task.Delay(500);
        await app.ScreenshotAsync("update-refused");
    }
}
