using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using Mosaic.Core.Browser;

namespace Mosaic.Core.Tests.Downloads;

/// <summary>
/// Runs on Windows against a published Mosaic.exe: the one <c>MOSAIC_APP_EXE</c> names (CI's
/// post-publish end-to-end step, x64 and ARM64), or with <c>MOSAIC_DOWNLOADS_E2E=1</c> one this
/// test publishes itself with <c>scripts\build.ps1</c>.
/// </summary>
public sealed class DownloadsEndToEndFactAttribute : FactAttribute
{
    public DownloadsEndToEndFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Drives the Windows app.";
        else if (DownloadsEndToEndTests.NamedApp() is null && !DownloadsEndToEndTests.MayPublish())
        {
            Skip = "Set MOSAIC_APP_EXE to a published Mosaic.exe (or MOSAIC_DOWNLOADS_E2E=1) to drive the app's downloads.";
        }
    }
}

/// <summary>Tests that start Mosaic itself: one at a time (one automation pipe, one instance).</summary>
[CollectionDefinition("Mosaic app", DisableParallelization = true)]
public sealed class MosaicAppCollection;

/// <summary>
/// Mosaic's downloads end to end on Windows: the real app (WinUI, WebView2, Gecko) through the
/// automation pipe, downloading from a local throttled server, checked through <c>dump</c>.
/// </summary>
[Collection("Mosaic app")]
public sealed class DownloadsEndToEndTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("mosaic-dl-e2e-").FullName;
    private readonly ThrottledServer server = new();
    private Process? app;

    /// <summary>Where screenshots, the dump and diagnostics go: the smoke job's uploaded folder in CI.</summary>
    private static readonly string Evidence = WindowsFolder() is { } folder && NamedApp() is not null
        ? Path.Combine(folder.FullName, "artifacts", "smoke", "downloads", Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? "app")
        : Path.Combine(Path.GetTempPath(), "mosaic-dl-e2e-evidence");

    public static string? NamedApp() =>
        Environment.GetEnvironmentVariable("MOSAIC_APP_EXE") is { Length: > 0 } named && File.Exists(named) ? Path.GetFullPath(named) : null;

    public static bool MayPublish() => Environment.GetEnvironmentVariable("MOSAIC_DOWNLOADS_E2E") == "1";

    /// <summary>The repository's <c>windows</c> folder.</summary>
    private static DirectoryInfo? WindowsFolder()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "scripts", "build.ps1"))) return folder;
        }
        return null;
    }

    /// <summary>MOSAIC_APP_EXE, or the app published now into <c>windows\publish\win-x64</c>.</summary>
    private static async Task<string> AppAsync()
    {
        if (NamedApp() is { } named) return named;
        var windows = WindowsFolder();
        Assert.NotNull(windows);
        var exe = Path.Combine(windows.FullName, "publish", "win-x64", "Mosaic.exe");
        var start = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = windows.FullName,
        };
        foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(windows.FullName, "scripts", "build.ps1"), "-Runtime", "win-x64", "-SkipTests" })
        {
            start.ArgumentList.Add(argument);
        }
        using var publish = Process.Start(start)!;
        var output = publish.StandardOutput.ReadToEndAsync();
        var errors = publish.StandardError.ReadToEndAsync();
        await publish.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(15));
        Assert.True(publish.ExitCode == 0 && File.Exists(exe), $"Publishing failed ({publish.ExitCode}):\n{await output}\n{await errors}");
        return exe;
    }

    public void Dispose()
    {
        try
        {
            if (app is { HasExited: true })
            {
                // It ended on its own: keep what Windows says about it next to the trace.
                File.AppendAllText(Path.Combine(Evidence, "mosaic-exit.txt"), $"Mosaic exited with code 0x{app.ExitCode:X8} at {app.ExitTime:O}\n");
                try
                {
                    var events = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, RedirectStandardOutput = true };
                    foreach (var argument in new[] { "-NoProfile", "-Command",
                        "Get-WinEvent -FilterHashtable @{LogName='Application'; StartTime=(Get-Date).AddMinutes(-15)} -ErrorAction SilentlyContinue | Where-Object { $_.Message -match 'Mosaic|WebView2|msedgewebview2' } | Select-Object -First 8 | Format-List TimeCreated, ProviderName, Id, Message | Out-String -Width 400" })
                    {
                        events.ArgumentList.Add(argument);
                    }
                    using var query = Process.Start(events)!;
                    File.AppendAllText(Path.Combine(Evidence, "mosaic-exit.txt"), query.StandardOutput.ReadToEnd());
                    query.WaitForExit(30_000);
                }
                catch (Exception) { }
            }
            if (app is { HasExited: false })
            {
                try { Send("quit").Wait(TimeSpan.FromSeconds(5)); }
                catch (Exception) { }
                if (!app.WaitForExit(10_000)) app.Kill(entireProcessTree: true);
            }
        }
        finally
        {
            app?.Dispose();
            server.Dispose();
            try { Directory.Delete(root, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private async Task<JsonObject> Send(string command, string? value = null)
    {
        using var pipe = new NamedPipeClientStream(".", Automation.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(10_000);
        var request = new JsonObject { ["do"] = command };
        if (value is not null) request["value"] = value;
        var bytes = Encoding.UTF8.GetBytes(request.ToJsonString() + "\n");
        await pipe.WriteAsync(bytes);
        await pipe.FlushAsync();
        using var reader = new StreamReader(pipe, Encoding.UTF8);
        var line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60)) ?? "{}";
        return JsonNode.Parse(line)!.AsObject();
    }

    private async Task Ok(string command, string? value = null)
    {
        var reply = await Send(command, value);
        Assert.True(reply["ok"]?.GetValue<bool>() == true, $"{command} {value}: {reply.ToJsonString()}");
    }

    private async Task<JsonObject> Downloads() => (await Send("dump"))["state"]!["downloads"]!.AsObject();

    private static IEnumerable<JsonObject> Items(JsonObject downloads) => downloads["items"]!.AsArray().OfType<JsonObject>();

    private async Task<JsonObject> Until(Func<JsonObject, bool> condition, string what, double seconds = 60)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var downloads = await Downloads();
            if (condition(downloads)) return downloads;
            Assert.True(clock.Elapsed.TotalSeconds < seconds, $"Timed out waiting for {what}: {downloads.ToJsonString()}");
            await Task.Delay(250);
        }
    }

    /// <summary>Every value under <paramref name="node"/> (at any depth) whose key is <paramref name="key"/>.</summary>
    private static IEnumerable<JsonNode> Find(JsonNode node, string key)
    {
        switch (node)
        {
            case JsonObject json:
                foreach (var (name, value) in json)
                {
                    if (value is null) continue;
                    if (name == key) yield return value;
                    foreach (var found in Find(value, key)) yield return found;
                }
                break;
            case JsonArray array:
                foreach (var value in array.OfType<JsonNode>())
                {
                    foreach (var found in Find(value, key)) yield return found;
                }
                break;
        }
    }

    private static JsonObject? Item(JsonObject downloads, string fileName) =>
        Items(downloads).FirstOrDefault(item => item["fileName"]?.GetValue<string>() == fileName);

    private static string State(JsonObject downloads, string fileName) => Item(downloads, fileName)?["state"]?.GetValue<string>() ?? "";

    private async Task StartAppAsync()
    {
        var exe = await AppAsync();
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
        start.ArgumentList.Add(Automation.Flag);
        start.Environment["MOSAIC_DATA_DIR"] = Path.Combine(root, "data");
        Directory.CreateDirectory(Evidence);
        start.Environment["MOSAIC_TRACE_FILE"] = Path.Combine(Evidence, "mosaic-trace.log");
        start.RedirectStandardError = true;
        // The isolated data folder has no Gecko of its own: use the one bootstrap.ps1 installed.
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mosaic", "Engines", "Firefox", "firefox.exe");
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MOSAIC_GECKO_EXE")) && File.Exists(installed))
        {
            start.Environment["MOSAIC_GECKO_EXE"] = installed;
        }
        app = Process.Start(start)!;
        var errors = Path.Combine(Evidence, "mosaic-stderr.log");
        app.ErrorDataReceived += (_, line) => { if (line.Data is not null) try { File.AppendAllText(errors, line.Data + "\n"); } catch (IOException) { } };
        app.BeginErrorReadLine();
        var clock = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                if ((await Send("dump"))["ok"]?.GetValue<bool>() == true) return;
            }
            catch (Exception error) when (error is TimeoutException or IOException)
            {
            }
            Assert.False(app.HasExited, $"Mosaic exited with code {(app.HasExited ? app.ExitCode : 0)}");
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), "Mosaic's automation pipe never answered.");
            await Task.Delay(500);
        }
    }

    [DownloadsEndToEndFact]
    public async Task DownloadsInBothEnginesWithMarkOfTheWebWarningsAndQuestions()
    {
        server.Serve("files/report.pdf", ThrottledServer.Pattern(200_000), "application/pdf", "attachment; filename=\"report.pdf\"");
        server.Serve("files/big.bin", ThrottledServer.Pattern(3_000_000), disposition: "attachment; filename=\"big.bin\"", bytesPerSecond: 300_000);
        server.Serve("files/tool.iso", ThrottledServer.Pattern(10_000), "application/octet-stream", "attachment; filename=\"tool.iso\"");
        server.Serve("files/setup.exe", ThrottledServer.Pattern(10_000), "application/x-msdownload", "attachment; filename=\"setup.exe\"");
        server.Serve("files/gecko.zip", ThrottledServer.Pattern(120_000), "application/zip");
        server.Serve("files/helper.txt", ThrottledServer.Pattern(5_000), "text/plain", "attachment; filename=\"helper.txt\"");
        server.Serve("files/chosen.txt", ThrottledServer.Pattern(5_000), "text/plain", "attachment; filename=\"chosen.txt\"");

        await StartAppAsync();
        var folder = Path.Combine(root, "Downloads");
        await Ok("downloadsFolder", folder);
        var state = await Downloads();
        Assert.Equal(folder, state["folder"]!.GetValue<string>());
        Assert.False(string.IsNullOrEmpty(state["knownDownloadsFolder"]?.GetValue<string>()));

        // SmartScreen is off only because this is an isolated scripted run.
        Assert.False(state["smartScreen"]!.GetValue<bool>());

        // "download <url>" before any Chromium tab exists still downloads in Chromium.
        server.Serve("files/first.txt", ThrottledServer.Pattern(4_000), "text/plain", "attachment; filename=\"first.txt\"");
        await Ok("download", server.Url("files/first.txt"));
        state = await Until(d => State(d, "first.txt") == "completed", "first.txt (helper, no Chromium tab yet) to complete");
        Assert.Equal("chromium", Item(state, "first.txt")!["engine"]!.GetValue<string>());
        Assert.NotEqual("", state["lastNotification"]!.GetValue<string>());

        // Chromium: a page link that is an attachment.
        await Ok("engine", "chromium");
        await Ok("navigate", server.Url("files/report.pdf"));
        state = await Until(d => State(d, "report.pdf") == "completed", "report.pdf (Chromium) to complete");
        var report = Item(state, "report.pdf")!;
        Assert.Equal("chromium", report["engine"]!.GetValue<string>());
        Assert.Equal(Path.Combine(folder, "report.pdf"), report["path"]!.GetValue<string>());
        Assert.Equal(3, report["zoneId"]!.GetValue<int>());
        Assert.Contains("HostUrl=" + server.Url("files/report.pdf"), report["markOfTheWeb"]!.GetValue<string>());
        Assert.Equal(200_000, new FileInfo(Path.Combine(folder, "report.pdf")).Length);
        // Announced: in Mosaic when it is in front, as a Windows notification otherwise.
        var whole = (await Send("dump"))["state"]!.AsObject();
        Assert.True(
            (whole["notice"]?.GetValue<string>() ?? "").Contains("report.pdf") ||
            state["lastNotification"]!.GetValue<string>().Contains("report.pdf"),
            "finished download announced: " + whole["notice"] + " / " + state["lastNotification"]);

        // Duplicate: the same address again asks first.
        await Ok("navigate", server.Url("files/report.pdf"));
        state = await Until(d => d["pendingPrompt"] is JsonObject prompt && prompt["kind"]?.GetValue<string>() == "duplicate", "the duplicate question");
        await Ok("downloadPromptAnswer", "2");
        state = await Until(d => d["pendingPrompt"] is null, "the question to close");
        Assert.Single(Items(state), item => item["fileName"]!.GetValue<string>().StartsWith("report", StringComparison.Ordinal));

        // A slow file: progress, pause, resume, finish.
        await Ok("navigate", server.Url("files/big.bin"));
        state = await Until(d => Item(d, "big.bin")?["receivedBytes"]?.GetValue<long>() > 100_000, "big.bin to make progress");
        Assert.True(state["activeCount"]!.GetValue<int>() >= 1);
        Assert.True(state["downloadingTabs"]!.GetValue<int>() >= 1, "the tab is kept awake while it downloads");
        Assert.Equal("normal", state["taskbar"]?["state"]?.GetValue<string>());
        await Ok("downloadPause", "big.bin");
        await Until(d => State(d, "big.bin") == "paused", "big.bin to pause");
        await Ok("downloadResume", "big.bin");
        await Until(d => State(d, "big.bin") == "completed", "big.bin to complete", 90);
        Assert.Equal(3_000_000, new FileInfo(Path.Combine(folder, "big.bin")).Length);
        state = await Until(d => d["activeCount"]!.GetValue<int>() == 0, "nothing running");
        Assert.Equal(0, state["downloadingTabs"]!.GetValue<int>());
        Assert.Null(state["taskbar"]);

        // A disk image (which Windows mounts with a double-click): kept, but flagged until acknowledged.
        await Ok("navigate", server.Url("files/tool.iso"));
        state = await Until(d => State(d, "tool.iso") == "completed", "tool.iso to complete");
        Assert.Equal("DiskImage", Item(state, "tool.iso")!["risk"]!.GetValue<string>());
        Assert.StartsWith("This file is a disk image", Item(state, "tool.iso")!["warning"]!.GetValue<string>());
        await Ok("downloadKeep", "tool.iso");
        Assert.Equal("", Item(await Downloads(), "tool.iso")!["warning"]!.GetValue<string>());

        // A program: kept, but flagged until acknowledged.
        await Ok("navigate", server.Url("files/setup.exe"));
        state = await Until(d => State(d, "setup.exe") == "completed", "setup.exe to complete");
        var setup = Item(state, "setup.exe")!;
        Assert.Equal("Application", setup["risk"]!.GetValue<string>());
        Assert.Equal("This file is a program.", setup["warning"]!.GetValue<string>());
        await Ok("downloadKeep", "setup.exe");
        Assert.Equal("", Item(await Downloads(), "setup.exe")!["warning"]!.GetValue<string>());

        // "download <url>": Chromium's hidden helper fetches it.
        await Ok("download", server.Url("files/helper.txt"));
        state = await Until(d => State(d, "helper.txt") == "completed", "helper.txt to complete");
        Assert.Equal("chromium", Item(state, "helper.txt")!["engine"]!.GetValue<string>());

        // Ask where to save, answered by script.
        await Ok("downloadsSetting", "askWhereToSave=on");
        await Ok("navigate", server.Url("files/chosen.txt"));
        await Until(d => d["pendingPrompt"] is JsonObject prompt && prompt["kind"]?.GetValue<string>() == "save", "the save question");
        var chosen = Path.Combine(root, "Elsewhere", "picked.txt");
        await Ok("downloadPromptSave", chosen);
        await Until(d => State(d, "picked.txt") == "completed", "picked.txt to complete");
        Assert.True(File.Exists(chosen));
        await Ok("downloadsSetting", "askWhereToSave=off");

        // Gecko: a download Mosaic starts in the Mozilla engine.
        await Ok("downloadGecko", server.Url("files/gecko.zip"));
        state = await Until(d => State(d, "gecko.zip") == "completed", "gecko.zip (Gecko) to complete", 120);
        var zip = Item(state, "gecko.zip")!;
        Assert.Equal("gecko", zip["engine"]!.GetValue<string>());
        Assert.Equal(3, zip["zoneId"]!.GetValue<int>());
        Assert.True(state["geckoWatching"]!.GetValue<bool>());

        // Clicking a notification opens mosaic://downloads (an internal page, not an engine's).
        await Ok("downloadNotificationClick", "report.pdf");
        var opened = Stopwatch.StartNew();
        while (true)
        {
            var tabs = (await Send("dump"))["state"]!["tabs"]!.AsArray().OfType<JsonObject>().ToList();
            if (tabs.Any(tab => tab["url"]?.GetValue<string>() == "mosaic://downloads" && tab["selected"]?.GetValue<bool>() == true)) break;
            Assert.True(opened.Elapsed < TimeSpan.FromSeconds(10), "the Downloads page did not open: " + new JsonArray([.. tabs.Select(t => (JsonNode)t.DeepClone())]).ToJsonString());
            await Task.Delay(250);
        }
        await Ok("downloadsPage");

        // In the real shell: the toolbar button is mounted (not a placeholder), its flyout opens
        // over the page (Gecko hidden under it), and window screenshots show all three.
        var shellShots = Evidence;
        Directory.CreateDirectory(shellShots);
        var shell = (await Send("dump"))["state"]!["shell"]!;
        Assert.True(Find(shell, "rendered").Any(node => node.GetValueKind() == System.Text.Json.JsonValueKind.True), "the composed shell is rendered: " + shell.ToJsonString());
        Assert.DoesNotContain("downloads", Find(shell, "placeholders").OfType<JsonArray>().SelectMany(array => array).Select(node => node!.GetValue<string>()));
        await Ok("downloadsPopover", "false");
        await Ok("screenshot", Path.Combine(shellShots, "window-button.png"));
        await Ok("downloadsPopover", "true");
        var flyout = Stopwatch.StartNew();
        while (!Find((await Send("dump"))["state"]!["shell"]!, "pageCovers").OfType<JsonArray>().SelectMany(array => array)
                   .Any(node => node!.GetValue<string>() == "downloads.flyout"))
        {
            Assert.True(flyout.Elapsed < TimeSpan.FromSeconds(10), "the downloads flyout never opened in the shell");
            await Task.Delay(250);
        }
        await Task.Delay(500);
        await Ok("screenshot", Path.Combine(shellShots, "window-flyout.png"));
        await Ok("downloadsPopover", "false");
        await Ok("downloadsPage");
        await Task.Delay(1000);
        await Ok("screenshot", Path.Combine(shellShots, "window-page.png"));

        // Search, the flyout, the page, and the views rendered to PNGs.
        await Ok("downloadsSearch", "report");
        Assert.Equal(1, (await Downloads())["filteredCount"]!.GetValue<int>());
        await Ok("downloadsSearch", "");
        await Ok("downloadsPopover", "true");
        Assert.True((await Downloads())["popoverShown"]!.GetValue<bool>());
        await Ok("downloadsPopover", "false");
        // Into the smoke job's uploaded folder when there is one, so the views can be looked at.
        var shots = Evidence;
        var snapshots = Path.Combine(shots, "downloads");
        await Ok("downloadsSnapshot", snapshots);
        foreach (var suffix in new[] { "popover", "page", "settings", "button" })
        {
            // The idle button is one glyph in 60×44, a few hundred bytes of PNG.
            Assert.True(new FileInfo($"{snapshots}-{suffix}.png").Length > (suffix == "button" ? 150 : 5000), $"{suffix} snapshot");
        }

        // The history file is written in the macOS format.
        var historyFile = state["historyFile"]!.GetValue<string>();
        var history = JsonNode.Parse(File.ReadAllText(historyFile))!.AsObject();
        Assert.Equal(1, history["version"]!.GetValue<int>());
        Assert.True(history["downloads"]!.AsArray().Count >= 7);
        await File.WriteAllTextAsync(Path.Combine(shots, "downloads-dump.json"), (await Downloads()).ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));

        // Clearing keeps the files.
        await Ok("downloadsClear");
        Assert.Empty(Items(await Downloads()));
        Assert.True(File.Exists(Path.Combine(folder, "report.pdf")));
    }
}
