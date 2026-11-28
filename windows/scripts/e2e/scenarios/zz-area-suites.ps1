# area-suites: the end-to-end checks that areas ship themselves, run against the same published
# app, each as one result. They start their own Mosaic (the pipe name is fixed), so the runner
# starts none for this area. Runs last: nothing else may hold \\.\pipe\mosaic-automation.

function Invoke-ExternalSuite {
    <#
    .SYNOPSIS
        Runs a program (an area's script or test run) with a time-out, logs its output to
        areas\area-suites\<name>.log, and fails with the end of the log when it fails.
    #>
    param(
        [Parameter(Mandatory = $true)] [string]$Name,
        [Parameter(Mandatory = $true)] [string]$FilePath,
        [Parameter(Mandatory = $true)] [string[]]$Arguments,
        [hashtable]$Environment = @{},
        [int]$TimeoutMinutes = 15
    )
    $directory = Join-Path (Get-E2EConfig).OutputDirectory 'areas\area-suites'
    New-Item -ItemType Directory -Path $directory -Force | Out-Null
    $log = Join-Path $directory "$Name.log"
    $errors = Join-Path $directory "$Name.stderr.log"
    $saved = @{}
    foreach ($key in $Environment.Keys) {
        $saved[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
        [Environment]::SetEnvironmentVariable($key, [string]$Environment[$key], 'Process')
    }
    try {
        Write-Step "> $FilePath $($Arguments -join ' ')"
        $process = Start-Process -FilePath $FilePath -ArgumentList $Arguments -PassThru -NoNewWindow `
            -RedirectStandardOutput $log -RedirectStandardError $errors
        $null = $process.Handle
    }
    finally {
        foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key, $saved[$key], 'Process') }
    }
    if (-not $process.WaitForExit($TimeoutMinutes * 60000)) {
        Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
        Get-Process -Name 'Mosaic' -ErrorAction SilentlyContinue | Where-Object { $_.StartTime -ge $process.StartTime } | Stop-Process -Force -ErrorAction SilentlyContinue
        Add-Evidence $log
        throw "$Name did not finish within $TimeoutMinutes min (see areas\area-suites\$Name.log)"
    }
    Add-Evidence $log
    $tail = @(Get-Content -LiteralPath $log -Tail 25 -ErrorAction SilentlyContinue) + @(Get-Content -LiteralPath $errors -Tail 10 -ErrorAction SilentlyContinue)
    foreach ($line in @($tail | Select-Object -Last 8)) { Write-Step "  | $line" }
    if ($process.ExitCode -ne 0) {
        $failed = @($tail | Where-Object { $_ -match '(?i)fail|error|timed out' } | Select-Object -Last 4) -join ' / '
        throw "$Name exited with code $($process.ExitCode): $failed (see areas\area-suites\$Name.log)"
    }
}

Register-Scenario -Area area-suites -Name 'passwords area: passwords.ps1 (both engines)' -NoApp -Todo 'Save prompt and autofill in both engines; never in private tabs; cross-origin frames refused' -Body {
    $script = [System.IO.Path]::GetFullPath((Join-Path (Get-E2EConfig).SiteDirectory '..\..\..\tests\Mosaic.Core.Tests\Passwords\e2e\passwords.ps1'))
    if (-not (Test-Path -LiteralPath $script)) { Skip-Pending "the passwords area's script is not in this build ($script)" }
    $out = Join-Path (Get-E2EConfig).OutputDirectory 'areas\area-suites\passwords'
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$script`"", '-AppPath', "`"$((Get-E2EConfig).AppPath)`"", '-OutputDirectory', "`"$out`"")
    if ((Get-E2EConfig).GeckoExe) { $arguments += @('-GeckoExe', "`"$((Get-E2EConfig).GeckoExe)`"") }
    Invoke-ExternalSuite -Name 'passwords' -FilePath (Get-Command powershell.exe).Source -Arguments $arguments
}

Register-Scenario -Area area-suites -Name 'canvas area: canvas-scenario.ps1' -NoApp -Todo 'Drag-and-drop layout canvas with undo/redo and keyboard editing' -Body {
    $script = [System.IO.Path]::GetFullPath((Join-Path (Get-E2EConfig).SiteDirectory '..\..\..\tests\Mosaic.Core.Tests\Canvas\Scenario\canvas-scenario.ps1'))
    if (-not (Test-Path -LiteralPath $script)) { Skip-Pending "the canvas area's script is not in this build ($script)" }
    $out = Join-Path (Get-E2EConfig).OutputDirectory 'areas\area-suites\canvas'
    $environment = @{}
    if ((Get-E2EConfig).GeckoExe) { $environment['MOSAIC_GECKO_EXE'] = (Get-E2EConfig).GeckoExe }
    Invoke-ExternalSuite -Name 'canvas' -FilePath (Get-Command powershell.exe).Source -Environment $environment `
        -Arguments @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$script`"", '-AppPath', "`"$((Get-E2EConfig).AppPath)`"", '-OutputDirectory', "`"$out`"")
}

Register-Scenario -Area area-suites -Name 'tabs area: tabs-scenario.ps1 (both engines)' -NoApp -Todo 'Groups and workspaces; session restore; sleeping tabs' -Body {
    $script = [System.IO.Path]::GetFullPath((Join-Path (Get-E2EConfig).SiteDirectory '..\..\..\tests\Mosaic.Core.Tests\Tabs\Scenario\tabs-scenario.ps1'))
    if (-not (Test-Path -LiteralPath $script)) { Skip-Pending "the tabs area's script is not in this build ($script)" }
    $out = Join-Path (Get-E2EConfig).OutputDirectory 'areas\area-suites\tabs'
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$script`"", '-AppPath', "`"$((Get-E2EConfig).AppPath)`"", '-OutputDirectory', "`"$out`"")
    if ((Get-E2EConfig).GeckoExe) { $arguments += @('-GeckoExe', "`"$((Get-E2EConfig).GeckoExe)`"") }
    Invoke-ExternalSuite -Name 'tabs' -FilePath (Get-Command powershell.exe).Source -Arguments $arguments
}

Register-Scenario -Area area-suites -Name 'downloads and system areas: their app end-to-end tests (dotnet test)' -NoApp -Todo 'Download manager for both engines: progress, pause/resume/cancel/retry, history, search' -Body {
    $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if (-not $dotnet) { Skip-Pending 'the .NET SDK is not installed here (the areas'' tests run with dotnet test)' }
    $project = [System.IO.Path]::GetFullPath((Join-Path (Get-E2EConfig).SiteDirectory '..\..\..\tests\Mosaic.Core.Tests\Mosaic.Core.Tests.csproj'))
    if (-not (Test-Path -LiteralPath $project)) { Skip-Pending "no test project at $project" }
    $results = Join-Path (Get-E2EConfig).OutputDirectory 'areas\area-suites'
    $environment = @{ MOSAIC_APP_EXE = (Get-E2EConfig).AppPath; MOSAIC_DOWNLOADS_E2E = '1' }
    if ((Get-E2EConfig).GeckoExe) { $environment['MOSAIC_GECKO_EXE'] = (Get-E2EConfig).GeckoExe }
    Invoke-ExternalSuite -Name 'dotnet-test-e2e' -FilePath $dotnet.Source -Environment $environment -TimeoutMinutes 25 -Arguments @(
        'test', "`"$project`"", '--configuration', 'Release',
        '--filter', '"FullyQualifiedName~SystemEndToEnd|FullyQualifiedName~DownloadsEndToEnd"',
        '--logger', "`"trx;LogFileName=area-e2e.trx`"", '--results-directory', "`"$results`"")
    $trx = Join-Path $results 'area-e2e.trx'
    if (Test-Path -LiteralPath $trx) {
        Add-Evidence $trx
        [xml]$xml = Get-Content -LiteralPath $trx -Raw
        $counters = $xml.TestRun.ResultSummary.Counters
        Write-Step "trx: total $($counters.total), passed $($counters.passed), failed $($counters.failed), not executed $($counters.notExecuted)"
        Assert-True ([int]$counters.passed -ge 1) 'at least one area end-to-end test ran and passed (not all skipped)'
    }
}
