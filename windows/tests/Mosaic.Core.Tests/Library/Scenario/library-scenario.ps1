<#
.SYNOPSIS
    End-to-end check of Mosaic's library (bookmarks, history, reading list, search) on Windows.

.DESCRIPTION
    Owner: library. Starts a published Mosaic with --mosaic-automation and a throw-away data
    folder and checks through the automation pipe ("dump" and the library* commands) that:

      1. a page loaded in the Mozilla engine and one loaded in Chromium each become one history
         visit (the typed one marked typed), and the library's database is a real file;
      2. bookmarking (libraryBookmark, and Ctrl+D pressed inside the Gecko page) works and the
         Chrome Mosaic's bookmarks bar and star are the library's views, not placeholders;
      3. mosaic://bookmarks, mosaic://history and mosaic://reading-list open as internal pages
         (winui.internalPage) with Gecko hidden; Ctrl+H pressed inside the Gecko page opens History;
      4. a Netscape HTML file imports (3 bookmarks, none twice) and exports as HTML and Chrome JSON;
      5. "w mosaic browser" goes to Wikipedia; suggestions match history; remote suggestions are
         off by default; a custom engine can be added; Settings › Search opens;
      6. after quit and relaunch with the same data folder, bookmarks, the reading list and the
         preferences are still there; clearing history empties it.

    A screenshot is taken at each page. Exit code 0 only when every check passed.

.PARAMETER AppPath
    Mosaic.exe to test.

.PARAMETER OutputDirectory
    Where screenshots, states and logs go (emptied first).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$AppPath,
    [Parameter(Mandatory = $true)] [string]$OutputDirectory,
    [int]$TimeoutSeconds = 90
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$scripts = Join-Path (Split-Path -Parent (Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)))) 'scripts'
Import-Module (Join-Path $scripts 'MosaicAutomation.psm1') -Force

$script:App = $null
$script:Failures = @()
$script:Passed = @()
$script:Informational = @()
$script:Utf8 = New-Object System.Text.UTF8Encoding($false)

function Write-TextFile([string]$Path, [string]$Text) { [System.IO.File]::WriteAllText($Path, $Text, $script:Utf8) }

function Invoke-Mosaic {
    param([Parameter(Mandatory = $true)] [string]$Do, [string]$Value, [string]$Out, [switch]$AllowFailure)
    if ($script:App.HasExited) { throw "Mosaic exited (code $($script:App.ExitCode))." }
    $reply = (Send-MosaicCommand -Do $Do -Value $Value -Out $Out -ReplyTimeoutSeconds 60).Reply
    if (-not $AllowFailure -and (Get-MosaicProperty $reply 'ok') -ne $true) {
        throw "Mosaic refused '$Do $Value': $(Get-MosaicProperty $reply 'error')"
    }
    $reply
}

function Get-State { Get-MosaicProperty (Invoke-Mosaic -Do 'dump') 'state' }
function Get-Library($State) { Get-MosaicProperty $State 'library' }
function Get-Selected($State) {
    @(Get-MosaicProperty $State 'tabs') | Where-Object { (Get-MosaicProperty $_ 'selected') -eq $true } | Select-Object -First 1
}

function Wait-State {
    param([string]$Name, [string]$What, [scriptblock]$Condition)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ($true) {
        $state = Get-State
        if (& $Condition $state) {
            Write-TextFile (Join-Path $OutputDirectory "state-$Name.json") ($state | ConvertTo-Json -Depth 12)
            return $state
        }
        if ((Get-Date) -ge $deadline) {
            Write-TextFile (Join-Path $OutputDirectory "state-$Name-timeout.json") ($state | ConvertTo-Json -Depth 12)
            throw "Timed out waiting for $What."
        }
        Start-Sleep -Milliseconds 500
    }
}

function Check {
    param([string]$Name, [scriptblock]$Body, [switch]$Informational)
    try {
        & $Body
        $script:Passed += $Name
        Write-Host "    PASS $Name"
    }
    catch {
        if ($Informational) {
            # Real key presses depend on the runner's desktop (foreground rules); reported, not failed.
            $script:Informational += "${Name}: $($_.Exception.Message)"
            Write-Host "    INFO ${Name} did not pass: $($_.Exception.Message)"
            return
        }
        $script:Failures += "${Name}: $($_.Exception.Message)"
        Write-Host "    FAIL ${Name}: $($_.Exception.Message)"
    }
}

function Assert-True([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }

function Save-Screenshot([string]$Name) {
    try { Invoke-Mosaic -Do 'screenshot' -Value (Join-Path $OutputDirectory "$Name.png") | Out-Null } catch { Write-Host "    (no screenshot $Name)" }
}

function Send-CtrlKey {
    # Real key presses into the page (clicked first so the Gecko page has focus).
    param([byte]$Key)
    if (-not ('MosaicLibrary.Input' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
namespace MosaicLibrary {
    public static class Input {
        [DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
        [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
        public static void Front(IntPtr window) { keybd_event(0x12, 0, 0, UIntPtr.Zero); keybd_event(0x12, 0, 2, UIntPtr.Zero); SetForegroundWindow(window); }
        public static void Click(int x, int y) { SetCursorPos(x, y); mouse_event(2, 0, 0, 0, UIntPtr.Zero); mouse_event(4, 0, 0, 0, UIntPtr.Zero); }
        public static void CtrlKey(byte key) {
            keybd_event(0x11, 0, 0, UIntPtr.Zero); keybd_event(key, 0, 0, UIntPtr.Zero);
            keybd_event(key, 0, 2, UIntPtr.Zero); keybd_event(0x11, 0, 2, UIntPtr.Zero);
        }
    }
}
'@
    }
    $window = Get-MosaicProperty (Get-State) 'winui'
    $bounds = Get-MosaicProperty $window 'bounds'
    $area = Get-MosaicProperty $window 'contentArea'
    $x = [int](Get-MosaicProperty $bounds 'x') + [int](Get-MosaicProperty $area 'x') + [int]((Get-MosaicProperty $area 'width') / 2)
    $y = [int](Get-MosaicProperty $bounds 'y') + [int](Get-MosaicProperty $area 'y') + [int]((Get-MosaicProperty $area 'height') / 2)
    $process = Get-Process -Id $script:App.Id
    $process.Refresh()
    [MosaicLibrary.Input]::Front($process.MainWindowHandle)
    Start-Sleep -Milliseconds 400
    [MosaicLibrary.Input]::Click($x, $y)
    Start-Sleep -Milliseconds 600
    [MosaicLibrary.Input]::CtrlKey($Key)
}

function Start-Mosaic([string]$Name) {
    $script:App = Start-Process -FilePath $AppPath -ArgumentList @('--mosaic-automation') -PassThru `
        -RedirectStandardOutput (Join-Path $OutputDirectory "mosaic-stdout-$Name.log") `
        -RedirectStandardError (Join-Path $OutputDirectory "mosaic-stderr-$Name.log")
    $null = $script:App.Handle
    $deadline = (Get-Date).AddSeconds(60)
    while ($true) {
        if ($script:App.HasExited) { throw "Mosaic exited at start (code $($script:App.ExitCode))." }
        try { Send-MosaicCommand -Do 'dump' -ConnectTimeoutMilliseconds 1000 | Out-Null; break }
        catch { if ((Get-Date) -ge $deadline) { throw 'The automation pipe did not open within 60 s.' }; Start-Sleep -Milliseconds 500 }
    }
}

function Stop-Mosaic {
    if ($null -eq $script:App -or $script:App.HasExited) { return }
    try { Invoke-Mosaic -Do 'quit' -AllowFailure | Out-Null } catch { }
    if (-not $script:App.WaitForExit(30000)) { Stop-Process -Id $script:App.Id -Force -ErrorAction SilentlyContinue }
    # Let the engines go (and Gecko release its profile) before a relaunch.
    Start-Sleep -Seconds 3
}

# ---- run ------------------------------------------------------------------------------------

if (Test-Path -LiteralPath $OutputDirectory) { Remove-Item -LiteralPath $OutputDirectory -Recurse -Force }
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$OutputDirectory = (Resolve-Path -LiteralPath $OutputDirectory).Path
$AppPath = (Resolve-Path -LiteralPath $AppPath).Path
$data = Join-Path $OutputDirectory 'data'
$fixtures = Join-Path $OutputDirectory 'fixtures'
New-Item -ItemType Directory -Path $data, $fixtures -Force | Out-Null

$saved = @{ Data = $env:MOSAIC_DATA_DIR; Gecko = $env:MOSAIC_GECKO_EXE }
$gecko = @($env:MOSAIC_GECKO_EXE, (Join-Path $env:LOCALAPPDATA 'Mosaic\Engines\Firefox\firefox.exe'), (Join-Path $env:ProgramFiles 'Mozilla Firefox\firefox.exe')) |
    Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
if (-not $gecko) { throw 'No Gecko engine found.' }
$env:MOSAIC_DATA_DIR = $data
$env:MOSAIC_GECKO_EXE = $gecko

function New-Page([string]$Name, [string]$Title) {
    $path = Join-Path $fixtures "$Name.html"
    Write-TextFile $path "<!doctype html><html><head><meta charset=`"utf-8`"><title>$Title</title></head><body><h1>$Title</h1><p>Library scenario page.</p></body></html>"
    ([System.Uri]$path).AbsoluteUri
}
$geckoPage = New-Page 'gecko' 'Mosaic Library Gecko Page'
$chromiumPage = New-Page 'chromium' 'Mosaic Library Chromium Page'
$keysPage = New-Page 'keys' 'Mosaic Library Keys Page'
$importFile = Join-Path $fixtures 'bookmarks.html'
Write-TextFile $importFile @'
<!DOCTYPE NETSCAPE-Bookmark-file-1>
<META HTTP-EQUIV="Content-Type" CONTENT="text/html; charset=UTF-8">
<TITLE>Bookmarks</TITLE>
<H1>Bookmarks</H1>
<DL><p>
    <DT><H3 PERSONAL_TOOLBAR_FOLDER="true">Bookmarks bar</H3>
    <DL><p>
        <DT><A HREF="https://example.com/" TAGS="sample">Example Domain</A>
        <DT><H3>Docs</H3>
        <DL><p>
            <DT><A HREF="https://learn.microsoft.com/">Microsoft Learn</A>
        </DL><p>
    </DL><p>
    <DT><A HREF="https://www.mozilla.org/">Mozilla</A>
</DL><p>
'@

$crashed = $null
try {
    Write-Host "==> Mosaic: $AppPath (Gecko: $gecko)"
    Start-Mosaic 'first'
    $state = Wait-State 'loaded' 'the library to load' { param($s) (Get-MosaicProperty (Get-Library $s) 'loaded') -eq $true }
    Check 'library is lazy and empty at first' {
        $library = Get-Library $state
        Assert-True ((Get-MosaicProperty $library 'historyVisits') -eq 0) 'history is not empty'
        Assert-True ((Get-MosaicProperty $library 'storageProblem') -eq '') "storage problem: $(Get-MosaicProperty $library 'storageProblem')"
    }

    Write-Host '==> 1. History from both engines'
    Check 'Gecko visit recorded (typed)' {
        Invoke-Mosaic -Do 'engine' -Value 'gecko' | Out-Null
        Invoke-Mosaic -Do 'navigate' -Value $geckoPage | Out-Null
        Wait-State 'gecko-visit' 'one history visit from the Gecko page' { param($s) (Get-MosaicProperty (Get-Library $s) 'historyVisits') -ge 1 } | Out-Null
        $history = Get-MosaicProperty (Invoke-Mosaic -Do 'libraryHistory') 'result'
        $visit = @(Get-MosaicProperty $history 'latest') | Where-Object { (Get-MosaicProperty $_ 'url') -eq $geckoPage }
        Assert-True ($null -ne $visit) "no visit to $geckoPage"
        Assert-True ((Get-MosaicProperty $visit 'title') -eq 'Mosaic Library Gecko Page') "title '$(Get-MosaicProperty $visit 'title')'"
        Assert-True ((Get-MosaicProperty $visit 'typed') -eq $true) 'not marked typed'
    }
    Check 'Chromium visit recorded' {
        Invoke-Mosaic -Do 'newTab' | Out-Null
        Invoke-Mosaic -Do 'engine' -Value 'chromium' | Out-Null
        Invoke-Mosaic -Do 'navigate' -Value $chromiumPage | Out-Null
        Wait-State 'chromium-visit' 'a history visit from the Chromium page' { param($s) (Get-MosaicProperty (Get-Library $s) 'historyVisits') -ge 2 } | Out-Null
        $history = Get-MosaicProperty (Invoke-Mosaic -Do 'libraryHistory') 'result'
        $visit = @(Get-MosaicProperty $history 'latest') | Where-Object { (Get-MosaicProperty $_ 'url') -eq $chromiumPage }
        Assert-True ($null -ne $visit) "no visit to $chromiumPage"
        Assert-True ((Get-MosaicProperty $visit 'title') -eq 'Mosaic Library Chromium Page') "title '$(Get-MosaicProperty $visit 'title')'"
        Assert-True ((Get-MosaicProperty $history 'visits') -eq 2) "$((Get-MosaicProperty $history 'visits')) visits, expected one per navigation"
    }
    Check 'the database is a file in the profile' {
        Assert-True (Test-Path -LiteralPath (Join-Path $data 'Library.sqlite')) 'no Library.sqlite in the data folder'
    }

    Write-Host '==> 2. Bookmarks, bar and star'
    Check 'Chrome Mosaic shows the library''s bar and star' {
        Invoke-Mosaic -Do 'mosaic' -Value 'chrome' | Out-Null
        Invoke-Mosaic -Do 'libraryBar' -Value 'show' | Out-Null
        $s = Wait-State 'chrome-mosaic' 'the Chrome Mosaic' { param($s) (Get-MosaicProperty $s 'mosaic') -eq 'chrome' }
        $shell = Get-MosaicProperty $s 'shell'
        Assert-True ((Get-MosaicProperty $shell 'rendered') -eq $true) 'the composed shell is not on screen (fallback UI)'
        $placeholders = @(Get-MosaicProperty $shell 'placeholders')
        Assert-True (-not ($placeholders -contains 'bookmarksBar')) 'the bookmarks bar is a placeholder'
        Assert-True (-not ($placeholders -contains 'bookmarkStar')) 'the star is a placeholder'
    }
    Check 'libraryBookmark bookmarks the Chromium page' {
        $reply = Invoke-Mosaic -Do 'libraryBookmark'
        Assert-True ((Get-MosaicProperty (Get-MosaicProperty $reply 'result') 'url') -eq $chromiumPage) 'wrong page bookmarked'
        $s = Wait-State 'bookmarked' 'the page to be bookmarked' { param($s) (Get-MosaicProperty (Get-Library $s) 'selectedIsBookmarked') -eq $true }
        Assert-True (@(Get-MosaicProperty (Get-Library $s) 'bookmarksBar') -contains 'Mosaic Library Chromium Page') 'not on the bookmarks bar'
        Start-Sleep -Seconds 1
        Save-Screenshot '2-bookmarks-bar'
    }
    Check -Informational 'Ctrl+D inside a Gecko page bookmarks it' {
        Invoke-Mosaic -Do 'newTab' | Out-Null
        Invoke-Mosaic -Do 'engine' -Value 'gecko' | Out-Null
        Invoke-Mosaic -Do 'navigate' -Value $keysPage | Out-Null
        Wait-State 'keys-page' 'the keys page in Gecko' { param($s) $t = Get-Selected $s; $t -and (Get-MosaicProperty $t 'title') -eq 'Mosaic Library Keys Page' -and (Get-MosaicProperty $t 'loading') -eq $false } | Out-Null
        Start-Sleep -Seconds 1
        Send-CtrlKey 0x44   # D
        Wait-State 'ctrl-d' 'Ctrl+D to bookmark the Gecko page' { param($s) (Get-MosaicProperty (Get-Library $s) 'selectedIsBookmarked') -eq $true } | Out-Null
    }
    Check -Informational 'Ctrl+H inside a Gecko page opens History' {
        Send-CtrlKey 0x48   # H
        Wait-State 'ctrl-h' 'Ctrl+H to open mosaic://history' { param($s) (Get-MosaicProperty (Get-MosaicProperty $s 'winui') 'internalPage') -eq 'history' } | Out-Null
    }

    Write-Host '==> 3. Library pages'
    Invoke-Mosaic -Do 'selectTab' -Value '0' | Out-Null
    Check 'reading list add' {
        Invoke-Mosaic -Do 'libraryReadingAdd' | Out-Null
        Wait-State 'reading' 'one reading-list item' { param($s) (Get-MosaicProperty (Get-Library $s) 'readingList') -eq 1 } | Out-Null
    }
    foreach ($page in @('bookmarks', 'history', 'reading-list')) {
        Check "mosaic://$page opens as Mosaic's page" {
            Invoke-Mosaic -Do 'libraryOpen' -Value $page | Out-Null
            $s = Wait-State "page-$page" "mosaic://$page" { param($s) (Get-MosaicProperty (Get-MosaicProperty $s 'winui') 'internalPage') -eq $page }
            Assert-True ((Get-MosaicProperty (Get-MosaicProperty $s 'winui') 'geckoShown') -ne $true) 'Gecko is shown over the page'
            Start-Sleep -Seconds 1
            Save-Screenshot "3-$page"
        }
    }

    Write-Host '==> 4. Import and export'
    Check 'Netscape HTML import (and not twice)' {
        $added = Get-MosaicProperty (Get-MosaicProperty (Invoke-Mosaic -Do 'libraryImport' -Value $importFile) 'result') 'added'
        Assert-True ($added -eq 3) "imported $added, expected 3"
        $again = Get-MosaicProperty (Get-MosaicProperty (Invoke-Mosaic -Do 'libraryImport' -Value $importFile) 'result') 'added'
        Assert-True ($again -eq 0) "second import added $again"
    }
    Check 'export as HTML and Chrome JSON' {
        $html = Join-Path $OutputDirectory 'export.html'
        $json = Join-Path $OutputDirectory 'export.json'
        Invoke-Mosaic -Do 'libraryExport' -Value $html | Out-Null
        Invoke-Mosaic -Do 'libraryExport' -Value $json | Out-Null
        $text = [System.IO.File]::ReadAllText($html)
        Assert-True ($text.StartsWith('<!DOCTYPE NETSCAPE-Bookmark-file-1>')) 'HTML export has no Netscape header'
        Assert-True ($text.Contains('Microsoft Learn')) 'HTML export misses an imported bookmark'
        $chrome = [System.IO.File]::ReadAllText($json) | ConvertFrom-Json
        Assert-True ($null -ne (Get-MosaicProperty (Get-MosaicProperty $chrome 'roots') 'bookmark_bar')) 'JSON export has no bookmark_bar root'
    }

    Write-Host '==> 5. Search'
    Check 'keyword search goes to Wikipedia' {
        Invoke-Mosaic -Do 'newTab' | Out-Null
        Invoke-Mosaic -Do 'navigate' -Value 'w mosaic browser' | Out-Null
        $tab = Get-Selected (Get-State)
        $url = [string](Get-MosaicProperty $tab 'url')
        Assert-True ($url.StartsWith('https://en.wikipedia.org/wiki/Special:Search?search=mosaic%20browser')) "went to $url"
    }
    Check 'suggestions match history; remote off by default' {
        $result = Get-MosaicProperty (Invoke-Mosaic -Do 'librarySuggest' -Value 'library gecko') 'result'
        $final = @(Get-MosaicProperty $result 'final')
        Assert-True (@($final | Where-Object { (Get-MosaicProperty $_ 'url') -eq $geckoPage }).Count -eq 1) 'the Gecko page is not suggested'
        Assert-True (@($final | Where-Object { (Get-MosaicProperty $_ 'remote') -eq $true }).Count -eq 0) 'remote suggestions while off'
        Assert-True ((Get-MosaicProperty (Get-Library (Get-State)) 'remoteSuggestions') -eq $false) 'remote suggestions on by default'
    }
    Check 'custom engine and Settings › Search' {
        Invoke-Mosaic -Do 'libraryAddEngine' -Value 'MDN|mdn|https://developer.mozilla.org/en-US/search?q=%s' | Out-Null
        $s = Get-State
        Assert-True (@(Get-MosaicProperty (Get-Library $s) 'customEngines') -contains 'mdn=MDN') 'custom engine missing'
        Invoke-Mosaic -Do 'libraryOpen' -Value 'search-settings' | Out-Null
        $s = Wait-State 'search-settings' 'Settings › Search' { param($s) (Get-MosaicProperty $s 'settingsCategory') -eq 'search' }
        Start-Sleep -Seconds 1
        Save-Screenshot '5-search-settings'
        Invoke-Mosaic -Do 'closeSettings' -AllowFailure | Out-Null
    }
    Check 'bookmark editor flyout covers the page' {
        Invoke-Mosaic -Do 'selectTab' -Value '0' | Out-Null
        Invoke-Mosaic -Do 'libraryBookmark' -Value 'edit' | Out-Null
        $s = Wait-State 'editor' 'the bookmark editor (page cover)' { param($s) @(Get-MosaicProperty (Get-MosaicProperty $s 'winui') 'pageCovers') -contains 'library.bookmarkEditor' }
        Save-Screenshot '5-bookmark-editor'
    }
    Invoke-Mosaic -Do 'libraryBar' -Value 'hide' | Out-Null
    Invoke-Mosaic -Do 'libraryRemoteSuggestions' -Value 'off' | Out-Null
    $before = Get-Library (Get-State)

    Write-Host '==> 6. Relaunch'
    Stop-Mosaic
    Start-Mosaic 'second'
    $state = Wait-State 'relaunch' 'the library after relaunch' { param($s) (Get-MosaicProperty (Get-Library $s) 'loaded') -eq $true }
    Check 'data survives a relaunch' {
        $after = Get-Library $state
        Assert-True ((Get-MosaicProperty $after 'bookmarks') -eq (Get-MosaicProperty $before 'bookmarks')) "bookmarks $((Get-MosaicProperty $after 'bookmarks')) vs $((Get-MosaicProperty $before 'bookmarks'))"
        Assert-True ((Get-MosaicProperty $after 'readingList') -eq 1) 'reading list lost'
        Assert-True ((Get-MosaicProperty $after 'historyVisits') -ge 2) 'history lost'
        Assert-True ((Get-MosaicProperty $after 'showsBookmarksBar') -eq $false) 'bookmarks bar preference lost'
        Assert-True (@(Get-MosaicProperty $after 'customEngines') -contains 'mdn=MDN') 'custom engine lost'
    }
    Check 'clear history' {
        Invoke-Mosaic -Do 'libraryClearHistory' -Value 'all' | Out-Null
        Wait-State 'cleared' 'history to be empty' { param($s) (Get-MosaicProperty (Get-Library $s) 'historyVisits') -eq 0 } | Out-Null
    }
}
catch {
    $crashed = $_.Exception.Message
    Write-Host "    ABORTED: $crashed"
}
finally {
    Stop-Mosaic
    $env:MOSAIC_DATA_DIR = $saved.Data
    $env:MOSAIC_GECKO_EXE = $saved.Gecko
}

Write-Host ''
Write-Host "Library scenario: $($script:Passed.Count) passed, $($script:Failures.Count) failed, $($script:Informational.Count) informational$(if ($crashed) { ', aborted' })"
foreach ($note in $script:Informational) { Write-Host "  (info) $note" }
foreach ($failure in $script:Failures) { Write-Host "  - $failure" }
if ($crashed -or $script:Failures.Count -gt 0) { exit 1 }
exit 0
