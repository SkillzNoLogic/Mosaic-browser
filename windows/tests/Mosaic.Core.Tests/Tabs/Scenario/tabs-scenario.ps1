<#
.SYNOPSIS
    Tabs area scenario: drives a published Mosaic through the automation pipe and checks each
    tabs item (windows/To Do.md, section "tabs") through "dump", with screenshots.

.DESCRIPTION
    Launches Mosaic with --mosaic-automation and a throw-away data folder, then:
      1. pin, duplicate, mute (Gecko through the agent, Chromium through WebView2);
      2. recently closed (tab), tab search;
      3. groups (create, add, collapse, expand, close and reopen as a group);
      4. workspaces (create, switch keeping the selection, move a tab, delete, reopen);
      5. reordering and duplicate-tab detection;
      6. sleeping tabs (timed, memory pressure, download exemption, wake on select);
      7. settings pages and views (renderTabsView, openSettings screenshots), Zen/Arc tab list;
      8. quit and relaunch: the session comes back, unselected tabs asleep;
      9. killed and relaunched: crash detected, tabs restored.
    Every check is recorded (PASS/FAIL) in results.txt in the output folder; the exit code is
    the number of failed checks (0 = all passed). Local pages only: no Internet needed.

    Entry point for qa's area-suites (scripts\e2e\scenarios\zz-area-suites.ps1), like the
    passwords and canvas suites: run it with powershell.exe -File, passing -AppPath,
    -OutputDirectory and (optionally) -GeckoExe; it starts and quits its own Mosaic (the pipe
    name is fixed) and needs no web server. Exit code = number of failed checks (0 = passed).
    windows\scripts is found relative to this file (or pass -ScriptsDirectory).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$AppPath,
    [Parameter(Mandatory = $true)] [string]$OutputDirectory,
    [string]$ScriptsDirectory,
    [string]$GeckoExe,
    [int]$TimeoutSeconds = 90
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

if (-not $ScriptsDirectory) { $ScriptsDirectory = Join-Path $PSScriptRoot '..\..\..\..\scripts' }
$ScriptsDirectory = (Resolve-Path -LiteralPath $ScriptsDirectory).Path
$AppPath = (Resolve-Path -LiteralPath $AppPath).Path
Import-Module (Join-Path $ScriptsDirectory 'MosaicAutomation.psm1') -Force

if (Test-Path -LiteralPath $OutputDirectory) { Remove-Item -LiteralPath $OutputDirectory -Recurse -Force }
New-Item -ItemType Directory -Path $OutputDirectory | Out-Null
$OutputDirectory = (Resolve-Path -LiteralPath $OutputDirectory).Path
$data = Join-Path $OutputDirectory 'data'
$pages = Join-Path $OutputDirectory 'pages'
New-Item -ItemType Directory -Path $data, $pages | Out-Null
$results = Join-Path $OutputDirectory 'results.txt'
$script:Failures = 0
$script:App = $null
$script:Launch = 0

if (-not $GeckoExe) {
    foreach ($candidate in @($env:MOSAIC_GECKO_EXE, (Join-Path $env:LOCALAPPDATA 'Mosaic\Engines\Firefox\firefox.exe'), (Join-Path $env:ProgramFiles 'Mozilla Firefox\firefox.exe'))) {
        if ($candidate -and (Test-Path -LiteralPath $candidate)) { $GeckoExe = $candidate; break }
    }
}
if (-not $GeckoExe) { throw 'No Gecko engine (set MOSAIC_GECKO_EXE or run bootstrap.ps1).' }

# ---- pages ----
$urls = @{}
foreach ($name in 'Alpha', 'Bravo', 'Charlie', 'Delta', 'Echo') {
    $path = Join-Path $pages "$($name.ToLower()).html"
    $html = "<!doctype html><html><head><meta charset=`"utf-8`"><title>Tabs $name</title></head><body style=`"font:24px sans-serif`"><h1>Tabs $name</h1></body></html>"
    [IO.File]::WriteAllText($path, $html, (New-Object Text.UTF8Encoding($false)))
    $urls[$name] = ([Uri]$path).AbsoluteUri
}

# ---- helpers ----
function Write-Result([string]$Status, [string]$Name, [string]$Detail) {
    $line = "$Status  $Name" + $(if ($Detail) { " - $Detail" } else { '' })
    Write-Host $line
    Add-Content -LiteralPath $results -Value $line -Encoding utf8
}

function Invoke-Tabs([string]$Do, [string]$Value, [string]$Out, [switch]$AllowFailure) {
    $result = Send-MosaicCommand -Do $Do -Value $Value -Out $Out -ReplyTimeoutSeconds 60
    if (-not $AllowFailure -and (Get-MosaicProperty $result.Reply 'ok') -ne $true) {
        throw "$Do $Value failed: $($result.Raw)"
    }
    $result.Reply
}

function Get-State { (Invoke-Tabs 'dump').state }

function Get-Area($state) { $state.tabsArea }

function Get-Visible($state) {
    $area = Get-Area $state
    @($area.visibleTabs | ForEach-Object { $state.tabs[$_] })
}

function Get-VisibleArea($state) {
    $area = Get-Area $state
    @($area.visibleTabs | ForEach-Object { $area.tabs[$_] })
}

function Select-Title([string]$Title) {
    $visible = Get-Visible (Get-State)
    $i = [array]::IndexOf(@($visible | ForEach-Object { $_.title }), $Title)
    if ($i -lt 0) { throw "No visible tab '$Title'." }
    Invoke-Tabs 'selectVisible' "$i" | Out-Null
}

function Get-SelectedTab($state) { $state.tabs | Where-Object { $_.selected } | Select-Object -First 1 }

function Wait-For([string]$What, [scriptblock]$Condition) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ($true) {
        $state = Get-State
        $ok = $false
        try { $ok = [bool](& $Condition $state) } catch { $ok = $false }
        if ($ok) { return $state }
        if ((Get-Date) -ge $deadline) {
            $file = Join-Path $OutputDirectory ("timeout-{0}.json" -f ($What -replace '[^A-Za-z0-9]+', '-'))
            ($state | ConvertTo-Json -Depth 12) | Out-File -LiteralPath $file -Encoding utf8
            throw "Timed out waiting for $What (state in $(Split-Path -Leaf $file))"
        }
        Start-Sleep -Milliseconds 400
    }
}

function Check([string]$Name, [scriptblock]$Body) {
    try {
        $detail = & $Body
        Write-Result 'PASS' $Name ([string]$detail)
    }
    catch {
        $script:Failures++
        Write-Result 'FAIL' $Name $_.Exception.Message
    }
}

function Assert-True([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }

function Save-Shot([string]$Name) {
    try { Invoke-Tabs 'screenshot' (Join-Path $OutputDirectory "$Name.png") | Out-Null } catch { Write-Host "    (screenshot $Name failed: $($_.Exception.Message))" }
}

function Save-StateFile([string]$Name) {
    (Get-State | ConvertTo-Json -Depth 12) | Out-File -LiteralPath (Join-Path $OutputDirectory "state-$Name.json") -Encoding utf8
}

function Start-App {
    $script:Launch++
    $env:MOSAIC_DATA_DIR = $data
    $env:MOSAIC_GECKO_EXE = $GeckoExe
    $script:App = Start-Process -FilePath $AppPath -ArgumentList '--mosaic-automation' -PassThru `
        -RedirectStandardOutput (Join-Path $OutputDirectory "mosaic-stdout-$($script:Launch).log") `
        -RedirectStandardError (Join-Path $OutputDirectory "mosaic-stderr-$($script:Launch).log")
    $null = $script:App.Handle
    $deadline = (Get-Date).AddSeconds(60)
    while ($true) {
        if ($script:App.HasExited) { throw "Mosaic exited during start-up (code $($script:App.ExitCode))." }
        try { Send-MosaicCommand -Do 'dump' -ConnectTimeoutMilliseconds 1000 | Out-Null; break }
        catch { if ((Get-Date) -ge $deadline) { throw 'The automation pipe did not open within 60 s.' }; Start-Sleep -Milliseconds 500 }
    }
    Wait-For 'the session to be restored (tabsArea.started)' { param($s) (Get-Area $s).started -eq $true } | Out-Null
}

function Stop-App([switch]$Kill) {
    if ($null -eq $script:App) { return }
    if ($Kill) {
        Stop-Process -Id $script:App.Id -Force -ErrorAction SilentlyContinue
    }
    else {
        try { Send-MosaicCommand -Do 'quit' -ReplyTimeoutSeconds 20 | Out-Null } catch { }
    }
    if (-not $script:App.WaitForExit(30000)) { Stop-Process -Id $script:App.Id -Force -ErrorAction SilentlyContinue }
    # Engines started by Mosaic (Gecko) that outlive a killed Mosaic.
    Get-CimInstance Win32_Process -ErrorAction SilentlyContinue |
        Where-Object { $_.CommandLine -and $_.CommandLine -like "*$data*" } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Seconds 2
    $script:App = $null
}

function Wait-Loaded([string]$Title, [string]$Engine) {
    Wait-For "the selected tab to show '$Title' on $Engine" {
        param($s)
        $tab = Get-SelectedTab $s
        $tab.title -eq $Title -and $tab.engine -eq $Engine -and $tab.loading -eq $false
    }
}

# ---- the scenario ----
try {
    Write-Host "==> Launch 1 ($AppPath)"
    Start-App
    Check 'Fresh profile: first run, one workspace' {
        $area = Get-Area (Get-State)
        Assert-True ($area.previousRun -eq 'firstRun') "previousRun is $($area.previousRun)"
        Assert-True (@($area.workspaces).Count -eq 1) "workspaces: $(@($area.workspaces).Count)"
        "session file $($area.sessionFile)"
    }

    Write-Host '==> 1. Pin, duplicate, mute'
    Invoke-Tabs 'engine' 'gecko' | Out-Null
    Invoke-Tabs 'navigate' $urls.Alpha | Out-Null
    Wait-Loaded 'Tabs Alpha' 'gecko' | Out-Null
    Invoke-Tabs 'newTab' $urls.Bravo | Out-Null
    Invoke-Tabs 'engine' 'chromium' | Out-Null
    Wait-Loaded 'Tabs Bravo' 'chromium' | Out-Null
    Check 'Pin moves the tab to the front' {
        Invoke-Tabs 'pin' '1' | Out-Null
        $s = Get-State
        $visible = Get-Visible $s
        Assert-True ($visible[0].title -eq 'Tabs Bravo') "first tab is $($visible[0].title)"
        Assert-True ((Get-VisibleArea $s)[0].pinned -eq $true) 'not pinned'
        Invoke-Tabs 'unpin' '0' | Out-Null
        $after = Get-Visible (Get-State)
        "pinned then unpinned; order now $(($after | ForEach-Object { $_.title }) -join ', ')"
    }
    Check 'Mute a Chromium tab through WebView2' {
        Select-Title 'Tabs Bravo'
        $s = Wait-Loaded 'Tabs Bravo' 'chromium'
        Invoke-Tabs 'mute' | Out-Null
        $s = Get-State
        $index = [array]::IndexOf(@($s.tabs), (Get-SelectedTab $s))
        $tab = (Get-Area $s).tabs[$index]
        Assert-True ($tab.muted -eq $true) 'muted flag not set'
        Assert-True ($tab.chromiumAudio -eq $true) 'no WebView2 audio adapter on the Chromium tab'
        'muted; WebView2 audio adapter attached'
    }
    Check 'Mute a Gecko tab through the agent' {
        $s = Get-State
        $visible = Get-Visible $s
        $i = [array]::IndexOf(@($visible | ForEach-Object { $_.title }), 'Tabs Alpha')
        Invoke-Tabs 'mute' "$i" | Out-Null
        $gecko = $visible[$i].geckoId
        $out = Join-Path $OutputDirectory 'gecko-page-activity.json'
        Start-Sleep -Milliseconds 800
        Invoke-Tabs 'geckoEval' 'pageActivity' $out | Out-Null
        $activity = Get-Content -LiteralPath $out -Raw | ConvertFrom-Json
        if ($activity -is [string]) { $activity = $activity | ConvertFrom-Json }
        $entry = @($activity) | Where-Object { $_.id -eq $gecko } | Select-Object -First 1
        Assert-True ($null -ne $entry) "Gecko does not list tab $gecko"
        Assert-True ($entry.muted -eq $true) "Gecko tab $gecko is not muted"
        Invoke-Tabs 'unmute' "$i" | Out-Null
        "Gecko tab $gecko muted in Gecko (pageActivity), then unmuted"
    }
    Check 'Duplicate opens the same page next to it' {
        $before = @((Get-State).tabs).Count
        Invoke-Tabs 'duplicate' | Out-Null
        $s = Wait-Loaded 'Tabs Bravo' 'chromium'
        Assert-True (@($s.tabs).Count -eq $before + 1) 'no new tab'
        $titles = @(Get-Visible $s | ForEach-Object { $_.title })
        Assert-True (@($titles | Where-Object { $_ -eq 'Tabs Bravo' }).Count -eq 2) "titles: $($titles -join ', ')"
        "tabs: $($titles -join ', ')"
    }

    Write-Host '==> 2. Recently closed, tab search'
    Check 'Ctrl+Shift+T reopens a closed tab in place' {
        Invoke-Tabs 'closeTab' | Out-Null
        $s = Get-State
        $closed = @((Get-Area $s).recentlyClosed)
        Assert-True ($closed.Count -ge 1 -and $closed[0].urls[0] -eq $urls.Bravo) 'not in Recently Closed'
        Invoke-Tabs 'tabEvent' 'tabs.reopenClosed' | Out-Null
        $s = Wait-Loaded 'Tabs Bravo' 'chromium'
        "reopened '$((Get-SelectedTab $s).title)' on $((Get-SelectedTab $s).engine)"
    }
    Check 'Tab search (Ctrl+Shift+A) filters open tabs' {
        Invoke-Tabs 'tabSearch' 'show' | Out-Null
        Invoke-Tabs 'tabSearchQuery' 'alpha' | Out-Null
        $area = Get-Area (Get-State)
        Assert-True ($area.tabSearchVisible -eq $true) 'not visible'
        Assert-True (@($area.tabSearchResults) -contains 'Tabs Alpha') "results: $(@($area.tabSearchResults) -join ', ')"
        $views = (Wait-For 'the tab search popup to open' { param($x) $x.tabsViews.searchOpen -eq $true }).tabsViews
        Assert-True ($views.overlays -ge 1) 'the tabs overlay is not mounted'
        Start-Sleep -Milliseconds 600
        Save-Shot '2-tab-search'
        Invoke-Tabs 'tabSearch' 'hide' | Out-Null
        Invoke-Tabs 'tabSearchQuery' '' | Out-Null
        "results: $(@($area.tabSearchResults) -join ', ')"
    }

    Write-Host '==> 3. Groups'
    Check 'Group, collapse, expand, close and reopen a group' {
        Invoke-Tabs 'selectVisible' '1' | Out-Null
        Invoke-Tabs 'group' 'Research|purple' | Out-Null
        Invoke-Tabs 'addToGroup' '2|Research' | Out-Null
        $area = Get-Area (Get-State)
        $group = @($area.groups) | Where-Object { $_.name -eq 'Research' }
        Assert-True ($null -ne $group -and $group.color -eq 'purple' -and @($group.tabs).Count -eq 2) "group: $($group | ConvertTo-Json -Compress)"
        Invoke-Tabs 'selectVisible' '1' | Out-Null
        Invoke-Tabs 'collapseGroup' 'Research' | Out-Null
        $s = Get-State
        Assert-True ((@((Get-Area $s).groups) | Where-Object { $_.name -eq 'Research' }).collapsed -eq $true) 'not collapsed'
        $selectedGroup = (Get-Area $s).tabs[[array]::IndexOf(@($s.tabs), (Get-SelectedTab $s))].group
        Assert-True ($selectedGroup -ne 'Research') 'selection stayed inside the collapsed group'
        Invoke-Tabs 'expandGroup' 'Research' | Out-Null
        Invoke-Tabs 'mosaic' 'zenArc' -AllowFailure | Out-Null
        $views = (Wait-For "the Zen/Arc sidebar to show the tabs area's vertical list with the group" {
            param($x) $x.tabsViews.verticalTabLists -ge 1 -and $x.tabsViews.verticalGroupHeaders -ge 1 }).tabsViews
        $listed = "vertical list: $($views.verticalGroupHeaders) group header(s), $($views.verticalTabRows) rows"
        Save-Shot '3-groups-zen-vertical-list'
        $count = @((Get-State).tabs).Count
        Invoke-Tabs 'closeGroup' 'Research' | Out-Null
        $s = Get-State
        Assert-True (@($s.tabs).Count -eq $count - 2) 'group tabs not closed'
        Assert-True ((Get-Area $s).recentlyClosed[0].kind -eq 'group') 'not one Recently Closed entry'
        Invoke-Tabs 'reopenClosed' | Out-Null
        $s = Get-State
        $group = @((Get-Area $s).groups) | Where-Object { $_.name -eq 'Research' }
        Assert-True ($null -ne $group -and @($group.tabs).Count -eq 2 -and $group.color -eq 'purple') 'group not restored'
        "Research (purple, 2 tabs) closed as one entry and reopened as a group; $listed"
    }

    Write-Host '==> 4. Workspaces'
    Check 'Workspaces keep their own tabs and selection; Gecko follows' {
        Invoke-Tabs 'selectVisible' '0' | Out-Null
        $before = (Get-SelectedTab (Get-State)).title
        Invoke-Tabs 'newWorkspace' 'Work' | Out-Null
        Invoke-Tabs 'engine' 'gecko' | Out-Null
        Invoke-Tabs 'navigate' $urls.Charlie | Out-Null
        $s = Wait-Loaded 'Tabs Charlie' 'gecko'
        Assert-True ((Get-Area $s).selectedWorkspace -eq 'Work') 'not in Work'
        Assert-True (@(Get-Visible $s).Count -eq 1) "Work shows $(@(Get-Visible $s).Count) tabs"
        Invoke-Tabs 'selectWorkspace' '0' | Out-Null
        $s = Get-State
        Assert-True ((Get-SelectedTab $s).title -eq $before) "back in Personal on '$((Get-SelectedTab $s).title)', expected '$before'"
        Invoke-Tabs 'selectWorkspace' 'Work' | Out-Null
        $s = Wait-For "Gecko to show Charlie again" { param($x) (Get-SelectedTab $x).title -eq 'Tabs Charlie' -and $x.geckoAttached -eq $true }
        Save-Shot '4-workspace-work'
        "Personal kept '$before'; Work shows Charlie with Gecko attached"
    }
    Check 'Move a tab to another workspace, delete and reopen a workspace' {
        Invoke-Tabs 'selectWorkspace' '0' | Out-Null
        Invoke-Tabs 'newTab' $urls.Delta | Out-Null
        Invoke-Tabs 'engine' 'gecko' | Out-Null
        Wait-Loaded 'Tabs Delta' 'gecko' | Out-Null
        Invoke-Tabs 'moveToWorkspace' 'Work' | Out-Null
        $s = Get-State
        $work = @((Get-Area $s).workspaces) | Where-Object { $_.name -eq 'Work' }
        Assert-True ($work.tabs -eq 2) "Work has $($work.tabs) tabs"
        Invoke-Tabs 'deleteWorkspace' 'Work' | Out-Null
        $s = Get-State
        Assert-True (@((Get-Area $s).workspaces).Count -eq 1) 'Work not deleted'
        Assert-True ((Get-Area $s).recentlyClosed[0].kind -eq 'workspace') 'not a workspace entry'
        Invoke-Tabs 'reopenClosed' | Out-Null
        $s = Get-State
        $work = @((Get-Area $s).workspaces) | Where-Object { $_.name -eq 'Work' }
        Assert-True ($null -ne $work -and $work.tabs -eq 2) 'Work not restored with its 2 tabs'
        Invoke-Tabs 'selectWorkspace' '0' | Out-Null
        'Delta moved to Work; Work deleted and reopened with 2 tabs'
    }

    Write-Host '==> 5. Reordering, duplicate detection'
    Check 'Drag-and-drop model: moveTab reorders the strip' {
        $before = @(Get-Visible (Get-State) | ForEach-Object { $_.title })
        Invoke-Tabs 'moveTab' "0|$($before.Count - 1)" | Out-Null
        $after = @(Get-Visible (Get-State) | ForEach-Object { $_.title })
        Assert-True ($after[-1] -eq $before[0]) "before: $($before -join ', '); after: $($after -join ', ')"
        "$($before -join ', ') -> $($after -join ', ')"
    }
    Check 'An address already open offers Switch to Tab' {
        Invoke-Tabs 'newTab' | Out-Null
        Invoke-Tabs 'navigate' $urls.Alpha | Out-Null
        $area = Get-Area (Get-State)
        Assert-True ($null -ne $area.PSObject.Properties['duplicateOffer']) 'no offer'
        Assert-True ($area.duplicateOffer.closesNewTab -eq $true) 'would not close the new tab'
        Wait-For 'the duplicate-tab notice to show' { param($x) $x.tabsViews.duplicateNoticeOpen -eq $true } | Out-Null
        Start-Sleep -Milliseconds 600
        Save-Shot '5-duplicate-offer'
        $count = @((Get-State).tabs).Count
        Invoke-Tabs 'acceptDuplicate' | Out-Null
        $s = Wait-For 'the existing Alpha tab to be selected' { param($x) (Get-SelectedTab $x).url -eq $urls.Alpha }
        Assert-True (@($s.tabs).Count -eq $count - 1) 'the new tab was not closed'
        'offered, switched to the open tab, new tab closed'
    }

    Write-Host '==> 6. Sleeping tabs'
    Check 'Inactive tabs sleep in both engines and wake when selected' {
        Invoke-Tabs 'newTab' $urls.Echo | Out-Null
        Invoke-Tabs 'engine' 'chromium' | Out-Null
        Wait-Loaded 'Tabs Echo' 'chromium' | Out-Null
        Invoke-Tabs 'selectVisible' '0' | Out-Null
        $s = Get-State
        $visible = Get-Visible $s
        for ($i = 0; $i -lt $visible.Count; $i++) { Invoke-Tabs 'ageTab' "$i|120" | Out-Null }
        Invoke-Tabs 'sleepCheck' | Out-Null
        $s = Get-State
        $visible = Get-Visible $s
        $areaTabs = Get-VisibleArea $s
        $echo = [array]::IndexOf(@($visible | ForEach-Object { $_.title }), 'Tabs Echo')
        Assert-True ($areaTabs[$echo].asleep -eq $true -and $visible[$echo].hasChromiumView -eq $false) 'Chromium tab not unloaded'
        $geckoAsleep = @(for ($i = 0; $i -lt $visible.Count; $i++) { if ($visible[$i].engine -eq 'gecko' -and $areaTabs[$i].asleep) { $i } })
        Assert-True ($geckoAsleep.Count -ge 1) 'no Gecko tab unloaded'
        Start-Sleep -Milliseconds 500
        Save-Shot '6-sleeping-tabs'
        Invoke-Tabs 'selectVisible' "$echo" | Out-Null
        $s = Wait-Loaded 'Tabs Echo' 'chromium'
        $index = [array]::IndexOf(@($s.tabs), (Get-SelectedTab $s))
        Assert-True ((Get-Area $s).tabs[$index].asleep -eq $false) 'still asleep after selecting'
        $gi = $geckoAsleep[0]
        Invoke-Tabs 'selectVisible' "$gi" | Out-Null
        $s = Wait-For 'the discarded Gecko tab to come back' { param($x) $t = Get-SelectedTab $x; $t.engine -eq 'gecko' -and $t.loading -eq $false -and $t.title -like 'Tabs *' }
        "asleep: $((Get-Area (Get-State)).asleep); Chromium tab reloaded, Gecko tab restored by Gecko ('$((Get-SelectedTab $s).title)')"
    }
    Check 'Memory pressure unloads sooner; downloading tabs are exempt' {
        $s = Get-State
        $visible = Get-Visible $s
        $selected = [array]::IndexOf(@($visible), ($visible | Where-Object { $_.selected } | Select-Object -First 1))
        $keep = if ($selected -eq 0) { 1 } else { 0 }
        Invoke-Tabs 'selectVisible' "$keep" | Out-Null
        Wait-For 'the tab to load' { param($x) (Get-SelectedTab $x).loading -eq $false } | Out-Null
        Invoke-Tabs 'downloadActive' "$keep|true" | Out-Null
        Invoke-Tabs 'selectVisible' "$selected" | Out-Null
        Wait-For 'the tab to load' { param($x) (Get-SelectedTab $x).loading -eq $false } | Out-Null
        Invoke-Tabs 'memoryPressure' 'critical' | Out-Null
        $s = Wait-For 'critical pressure to unload background tabs' { param($x) (Get-Area $x).memoryPressure -eq 'critical' -and (Get-Area $x).asleep -ge 1 }
        $areaTabs = Get-VisibleArea $s
        Assert-True ($areaTabs[$keep].asleep -eq $false -and $areaTabs[$keep].downloading -eq $true) 'the downloading tab was unloaded'
        Invoke-Tabs 'downloadActive' "$keep|false" | Out-Null
        Invoke-Tabs 'memoryPressure' 'normal' | Out-Null
        "critical: $((Get-Area $s).asleep) tabs asleep, downloading tab kept"
    }

    Write-Host '==> 7. Settings pages and views'
    Check 'Tabs & Workspaces and Performance settings pages' {
        foreach ($page in 'tabs', 'performance') {
            Invoke-Tabs 'openSettings' $page | Out-Null
            Start-Sleep -Milliseconds 900
            Save-Shot "7-settings-$page"
        }
        Invoke-Tabs 'closeSettings' -AllowFailure | Out-Null
        Invoke-Tabs 'tabSetting' 'inactiveMinutes=30' | Out-Null
        Assert-True ((Get-Area (Get-State)).settings.sleep.inactiveMinutes -eq 30) 'setting not applied'
        'screenshots taken; inactiveMinutes=30 applied'
    }
    Check 'renderTabsView draws each view' {
        $sizes = @()
        foreach ($view in 'tabsSettings', 'performanceSettings', 'tabSearch', 'verticalTabList', 'workspaces') {
            $png = Join-Path $OutputDirectory "view-$view.png"
            Invoke-Tabs 'renderTabsView' $view $png | Out-Null
            Assert-True ((Test-Path -LiteralPath $png) -and (Get-Item -LiteralPath $png).Length -gt 600) "$view not drawn"
            $sizes += "$view $((Get-Item -LiteralPath $png).Length) B"
        }
        $sizes -join '; '
    }
    Save-StateFile 'before-quit'

    Write-Host '==> 8. Quit and relaunch'
    $s = Get-State
    $expectedWorkspaces = @((Get-Area $s).workspaces | ForEach-Object { $_.name })
    $expectedTitles = @(Get-Visible $s | ForEach-Object { $_.url })
    $expectedSelected = (Get-SelectedTab $s).title
    Stop-App
    Check 'Session restored after quitting' {
        Start-App
        $s = Get-State
        $area = Get-Area $s
        Assert-True ($area.previousRun -eq 'clean') "previousRun: $($area.previousRun)"
        $workspaces = @($area.workspaces | ForEach-Object { $_.name })
        Assert-True (($workspaces -join '|') -eq ($expectedWorkspaces -join '|')) "workspaces: $($workspaces -join ', ')"
        $titles = @(Get-Visible $s | ForEach-Object { $_.url })
        Assert-True (($titles -join '|') -eq ($expectedTitles -join '|')) "tabs: $($titles -join ', ') (expected $($expectedTitles -join ', '))"
        $s = Wait-For 'the selected tab to load again' { param($x) (Get-SelectedTab $x).title -eq $expectedSelected -and (Get-SelectedTab $x).loading -eq $false }
        $awake = @($area.tabs | Where-Object { -not $_.asleep }).Count
        Assert-True ($area.asleep -ge @($s.tabs).Count - 2) "only $($area.asleep) of $(@($s.tabs).Count) asleep ($awake awake)"
        Save-Shot '8-restored'
        "$(@($s.tabs).Count) tabs back, $($area.asleep) asleep, selected '$expectedSelected'"
    }

    Write-Host '==> 9. Crash recovery'
    Invoke-Tabs 'navigate' $urls.Delta | Out-Null
    Wait-For 'Delta to load' { param($x) (Get-SelectedTab $x).title -eq 'Tabs Delta' } | Out-Null
    Invoke-Tabs 'saveSession' | Out-Null
    Stop-App -Kill
    Check 'A killed Mosaic is detected and its tabs restored' {
        Start-App
        $s = Get-State
        $area = Get-Area $s
        Assert-True ($area.previousRun -eq 'crashed') "previousRun: $($area.previousRun)"
        Assert-True ((Get-SelectedTab $s).title -eq 'Tabs Delta' -or (Get-SelectedTab $s).url -eq $urls.Delta) "selected: $((Get-SelectedTab $s).url)"
        Assert-True ($s.notice -like '*did not quit properly*') "notice: $($s.notice)"
        Save-Shot '9-after-crash'
        "notice: $($s.notice)"
    }

    Write-Host '==> 10. Crash with the start-page setting: the recovery banner'
    Invoke-Tabs 'tabSetting' 'startup=startPage' | Out-Null
    Invoke-Tabs 'saveSession' | Out-Null
    Start-Sleep -Seconds 2
    Stop-App -Kill
    Check 'After a crash with "Start page", a banner offers the tabs' {
        Start-App
        $s = Wait-For 'the crash-recovery banner' { param($x) (Get-Area $x).offersCrashRecovery -eq $true -and $x.tabsViews.crashBannerOpen -eq $true }
        $pagesBefore = (Get-Area $s).previousSessionPages
        Assert-True ($pagesBefore -ge 3) "previousSessionPages: $pagesBefore"
        Assert-True ((Get-SelectedTab $s).url -eq '') 'the start page is not in front'
        Save-Shot '10-crash-banner'
        Invoke-Tabs 'restoreSession' | Out-Null
        $s = Get-State
        Assert-True ((Get-Area $s).offersCrashRecovery -eq $false) 'banner still offered'
        Assert-True (@($s.tabs | Where-Object { $_.url -ne '' }).Count -ge $pagesBefore) "only $(@($s.tabs).Count) tabs after restoring"
        "banner offered $pagesBefore pages; restored"
    }
    Save-StateFile 'final'
}
catch {
    $script:Failures++
    Write-Result 'FAIL' 'scenario' $_.Exception.Message
}
finally {
    Stop-App
    Remove-Item -LiteralPath (Join-Path $data 'Chromium') -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath (Join-Path $data 'Gecko') -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ''
Write-Host "Tabs scenario: $script:Failures failed check(s). Results: $results"
exit $script:Failures
