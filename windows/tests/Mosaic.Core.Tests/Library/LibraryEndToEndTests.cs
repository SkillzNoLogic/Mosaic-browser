using System.Diagnostics;
using Xunit.Abstractions;

namespace Mosaic.Core.Tests.Library;

/// <summary>
/// End-to-end tests that start the real app share one automation pipe name, so they must not run
/// at the same time; this collection runs on its own, after the parallel ones. (Other areas'
/// end-to-end classes can join it with <c>[Collection(MosaicAppCollection.Name)]</c>.)
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class MosaicAppCollection
{
    public const string Name = "Mosaic app (end-to-end)";
}

/// <summary>Runs only on Windows with <c>MOSAIC_APP_EXE</c> naming a published Mosaic.exe.</summary>
public sealed class LibraryEndToEndFactAttribute : FactAttribute
{
    public LibraryEndToEndFactAttribute()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("MOSAIC_APP_EXE") is not { Length: > 0 } exe || !File.Exists(exe))
        {
            Skip = "Set MOSAIC_APP_EXE to a published Mosaic.exe (Windows) to run the library's end-to-end scenario.";
        }
    }
}

/// <summary>
/// The library in the running app: <c>Scenario/library-scenario.ps1</c> (bookmarks, history from
/// both engines, the library pages, import/export, keywords, persistence across a relaunch).
/// Its screenshots and states go to <c>windows/artifacts/smoke/library</c>, which CI uploads.
/// </summary>
[Collection(MosaicAppCollection.Name)]
public sealed class LibraryEndToEndTests(ITestOutputHelper output)
{
    [LibraryEndToEndFact]
    public void LibraryScenarioPassesInTheRealApp()
    {
        var windows = FindWindowsFolder();
        var script = Path.Combine(windows, "tests", "Mosaic.Core.Tests", "Library", "Scenario", "library-scenario.ps1");
        var outputDirectory = Path.Combine(windows, "artifacts", "smoke", "library");
        WaitForNoOtherMosaic();
        var start = new ProcessStartInfo("powershell.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in (string[])["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script,
                     "-AppPath", Environment.GetEnvironmentVariable("MOSAIC_APP_EXE")!, "-OutputDirectory", outputDirectory])
        {
            start.ArgumentList.Add(argument);
        }
        using var process = Process.Start(start)!;
        process.OutputDataReceived += (_, line) => { if (line.Data is not null) output.WriteLine(line.Data); };
        process.ErrorDataReceived += (_, line) => { if (line.Data is not null) output.WriteLine("stderr: " + line.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        if (!process.WaitForExit(TimeSpan.FromMinutes(12)))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("The library scenario did not finish within 12 minutes.");
        }
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"The library scenario failed (exit code {process.ExitCode}); see the output above and {outputDirectory}.");
    }

    private static string FindWindowsFolder()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Mosaic.slnx"))) return directory.FullName;
        }
        throw new DirectoryNotFoundException("The windows folder (with Mosaic.slnx) is not above the test output.");
    }

    /// <summary>Another end-to-end test may still have its Mosaic up on the pipe; wait for it to go.</summary>
    private static void WaitForNoOtherMosaic()
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(5);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var pipe = new System.IO.Pipes.NamedPipeClientStream(".", "mosaic-automation", System.IO.Pipes.PipeDirection.InOut);
                pipe.Connect(300);
            }
            catch (TimeoutException)
            {
                return;
            }
            Thread.Sleep(2000);
        }
    }
}
