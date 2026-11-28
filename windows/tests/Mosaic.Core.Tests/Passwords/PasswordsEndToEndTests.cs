using System.Diagnostics;
using System.Text;

namespace Mosaic.Core.Tests.Passwords;

/// <summary>Runs alone: every automated Mosaic listens on the same pipe name.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PasswordsEndToEndCollection
{
    public const string Name = "Passwords end to end";
}

/// <summary>
/// The passwords scenario (<c>Passwords/e2e/passwords.ps1</c>) against the published app named by
/// <c>MOSAIC_APP_EXE</c>, as the smoke job's end-to-end step runs it: both engines save, update,
/// fill, never-save, refuse cross-origin frames and stay quiet in private tabs; CSV import and
/// export; the views render; no password in <c>dump</c>. Screenshots and states go to
/// <c>windows/artifacts/smoke/passwords</c> (uploaded with the smoke output).
/// </summary>
[Collection(PasswordsEndToEndCollection.Name)]
public sealed class PasswordsEndToEndTests
{
    public sealed class AppFactAttribute : FactAttribute
    {
        public AppFactAttribute()
        {
            if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("MOSAIC_APP_EXE") is not { Length: > 0 } exe || !File.Exists(exe))
            {
                Skip = "Set MOSAIC_APP_EXE to a published Mosaic.exe (Windows) to run the passwords scenario.";
            }
        }
    }

    private static string WindowsFolder
    {
        get
        {
            for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            {
                var candidate = Path.Combine(folder.FullName, "windows");
                if (File.Exists(Path.Combine(candidate, "tests", "Mosaic.Core.Tests", "Passwords", "e2e", "passwords.ps1"))) return candidate;
                if (File.Exists(Path.Combine(folder.FullName, "tests", "Mosaic.Core.Tests", "Passwords", "e2e", "passwords.ps1"))) return folder.FullName;
            }
            throw new DirectoryNotFoundException("windows/tests/Mosaic.Core.Tests/Passwords/e2e/passwords.ps1 was not found.");
        }
    }

    [AppFact]
    public void BothEnginesSaveUpdateFillAndRefuseWhatTheyMust()
    {
        var windows = WindowsFolder;
        var script = Path.Combine(windows, "tests", "Mosaic.Core.Tests", "Passwords", "e2e", "passwords.ps1");
        var output = Path.Combine(windows, "artifacts", "smoke", "passwords");
        var start = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script,
                     "-AppPath", Environment.GetEnvironmentVariable("MOSAIC_APP_EXE")!, "-OutputDirectory", output })
        {
            start.ArgumentList.Add(argument);
        }
        var log = new StringBuilder();
        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (log) log.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (log) log.AppendLine(e.Data); };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        if (!process.WaitForExit(TimeSpan.FromMinutes(12)))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"The passwords scenario did not finish in 12 minutes.\n{log}");
        }
        process.WaitForExit();
        Console.WriteLine(log.ToString());
        Assert.True(process.ExitCode == 0, $"The passwords scenario failed (exit {process.ExitCode}):\n{log}");
    }
}
