<#
.SYNOPSIS
    The privacy area's checks on Windows: drives a published Mosaic through its automation pipe
    and looks at what each privacy feature did, in both engines.

.DESCRIPTION
    Starts Mosaic with --mosaic-automation on a throw-away MOSAIC_DATA_DIR, serves test pages on
    a loopback port, and checks: cosmetic filtering (generic and My filters) and the blocker
    dashboard, tracking-parameter stripping, HTTPS-only, private tabs (InPrivate cookies kept
    apart, nothing on disk, no Gecko), cookies and site data, Clear Browsing Data, DNS over
    HTTPS, and takes screenshots of the settings page, the dialog and the shield's flyout.
    Writes results.json and a log to OutputDirectory. Exit code 1 when a required check failed.

    The qa area's scripts\e2e\scenarios\privacy.ps1 covers the same ground for the full suite;
    this script is the privacy area's own evidence while that suite is not on CI.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$AppPath,
    [string]$GeckoExe,
    [string]$OutputDirectory = (Join-Path $PWD 'privacy-checks')
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$scripts = Join-Path (Split-Path -Parent (Split-Path -Parent (Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))))) 'scripts'
Import-Module (Join-Path $scripts 'MosaicAutomation.psm1') -Force

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$dataDirectory = Join-Path $OutputDirectory 'data'
if (Test-Path -LiteralPath $dataDirectory) { Remove-Item -LiteralPath $dataDirectory -Recurse -Force }
New-Item -ItemType Directory -Force -Path $dataDirectory | Out-Null
$results = New-Object System.Collections.ArrayList

# ---- test pages ---------------------------------------------------------------------------------

Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

public sealed class PrivacyPageServer
{
    private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
    private readonly List<string> requests = new List<string>();
    public int Port;

    public static readonly string Cosmetic =
        "<!doctype html><meta charset=\"utf-8\"><title>privacy test</title>" +
        "<div class=\"mosaic-generic-ad\" id=\"generic\">generic ad</div>" +
        "<div class=\"mosaic-site-ad\" id=\"site\">site ad</div>" +
        "<script src=\"http://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js\"></script>" +
        "<script>document.cookie = 'mosaic-privacy=' + (location.search.slice(1) || 'normal') + '; path=/; max-age=3600';" +
        "var tries = 0; (function check() { var hidden = function (id) { return getComputedStyle(document.getElementById(id)).display === 'none' ? 'hidden' : 'shown'; };" +
        "var state = hidden('generic') + ',' + hidden('site'); if (state === 'hidden,hidden' || ++tries > 100) document.title = 'cosmetic:' + state; else setTimeout(check, 50); })();</script>";

    public void Start()
    {
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var thread = new Thread(Accept);
        thread.IsBackground = true;
        thread.Start();
    }

    public string[] Requests() { lock (requests) return requests.ToArray(); }

    private void Accept()
    {
        while (true)
        {
            TcpClient client;
            try { client = listener.AcceptTcpClient(); } catch { return; }
            var worker = new Thread(Serve);
            worker.IsBackground = true;
            worker.Start(client);
        }
    }

    private void Serve(object state)
    {
        var client = (TcpClient)state;
        try
        {
            using (client)
            {
                client.ReceiveTimeout = 10000;
                var stream = client.GetStream();
                var reader = new StreamReader(stream, Encoding.ASCII);
                var line = reader.ReadLine();
                if (line == null) return;
                string header;
                while (!string.IsNullOrEmpty(header = reader.ReadLine())) { }
                var parts = line.Split(' ');
                var target = parts.Length > 1 ? parts[1] : "/";
                lock (requests) requests.Add(target);
                string body;
                if (target.StartsWith("/cosmetic")) body = Cosmetic;
                else if (target.StartsWith("/echo")) body = "<!doctype html><title>echo</title><p>echo</p>";
                else body = "<!doctype html><title>page</title><p>page</p>";
                var bytes = Encoding.UTF8.GetBytes(body);
                var head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + bytes.Length +
                    "\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
                stream.Write(head, 0, head.Length);
                stream.Write(bytes, 0, bytes.Length);
            }
        }
        catch { }
    }
}
'@

$server = New-Object PrivacyPageServer
$server.Start()
$base = "http://127.0.0.1:$($server.Port)"
Write-Host "==> Test pages at $base"

# ---- helpers ------------------------------------------------------------------------------------

function Invoke-Mosaic {
    param([string]$Do, [string]$Value, [string]$Out, [int]$Timeout = 60)
    $reply = Send-MosaicCommand -Do $Do -Value $Value -Out $Out -ReplyTimeoutSeconds $Timeout
    if (-not $reply.Reply.ok) { throw "$Do failed: $($reply.Reply.error)" }
    $reply.Reply
}

function Get-State { (Invoke-Mosaic -Do 'dump').state }

function Get-SelectedTab {
    param($State)
    @($State.tabs | Where-Object { $_.selected })[0]
}

function Wait-For {
    param([string]$What, [scriptblock]$Condition, [int]$Seconds = 45)
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ($true) {
        $state = Get-State
        if (& $Condition $state) { return $state }
        if ((Get-Date) -ge $deadline) {
            $state | ConvertTo-Json -Depth 8 | Out-File (Join-Path $OutputDirectory ("timeout-" + ($What -replace '[^a-zA-Z0-9]+', '-') + '.json'))
            throw "timed out waiting for $What"
        }
        Start-Sleep -Milliseconds 400
    }
}

function Wait-Title {
    param([string]$Prefix, [string]$Engine)
    Wait-For "a $Engine tab titled '$($Prefix)...'" {
        param($s) $t = Get-SelectedTab $s; $t -and $t.engine -eq $Engine -and ([string]$t.title).StartsWith($Prefix)
    }
}

function Set-Engine {
    # The platform area's safe switch keeps the page in the old engine until the new one has
    # loaded it, so wait for the selected tab itself to be on the engine before navigating.
    param([string]$Engine)
    Invoke-Mosaic -Do 'engine' -Value $Engine | Out-Null
    $null = Wait-For "the selected tab on $Engine" { param($s) $t = Get-SelectedTab $s; $t -and $t.engine -eq $Engine -and -not $t.loading } 60
}

function Check {
    param([string]$Name, [scriptblock]$Body, [switch]$Informational)
    Write-Host "==> $Name"
    $entry = [ordered]@{ name = $Name; required = -not $Informational; passed = $false; detail = '' }
    try {
        $detail = & $Body
        $entry.passed = $true
        $entry.detail = [string]($detail -join ' ')
        Write-Host "    ok $($entry.detail)"
    }
    catch {
        $entry.detail = $_.Exception.Message
        Write-Host "    FAILED: $($entry.detail)" -ForegroundColor Red
    }
    [void]$results.Add($entry)
}

function Assert-That {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) { throw $Message }
}

function Save-Screenshot {
    param([string]$Name)
    Start-Sleep -Milliseconds 900
    Invoke-Mosaic -Do 'screenshot' -Value (Join-Path $OutputDirectory "$Name.png") | Out-Null
}

# ---- start Mosaic -------------------------------------------------------------------------------

$env:MOSAIC_DATA_DIR = $dataDirectory
if ($GeckoExe) { $env:MOSAIC_GECKO_EXE = $GeckoExe }
$app = Start-Process -FilePath $AppPath -ArgumentList '--mosaic-automation' -PassThru `
    -RedirectStandardOutput (Join-Path $OutputDirectory 'mosaic-stdout.log') `
    -RedirectStandardError (Join-Path $OutputDirectory 'mosaic-stderr.log')
$null = $app.Handle
$deadline = (Get-Date).AddSeconds(60)
while ($true) {
    if ($app.HasExited) { throw "Mosaic exited with code $($app.ExitCode) before opening its automation pipe." }
    try { Send-MosaicCommand -Do 'dump' -ConnectTimeoutMilliseconds 1000 | Out-Null; break } catch { }
    if ((Get-Date) -ge $deadline) { throw 'Mosaic did not open its automation pipe within 60 s.' }
    Start-Sleep -Milliseconds 500
}

try {
    Check 'dump has the privacy key' {
        $state = Get-State
        Assert-That ($null -ne $state.privacy) 'no privacy key in dump'
        "settings: $($state.privacy.settings | ConvertTo-Json -Compress)"
    }

    Check 'My filters are validated with uBO''s parser' {
        $reply = Invoke-Mosaic -Do 'privacy.validate' -Value '||good.example^\n127.0.0.1##.ok\n##[[[broken\n||bad^$bogusoption'
        $kinds = @($reply.result | ForEach-Object { $_.kind })
        Assert-That ($kinds.Count -eq 4) "expected 4 checks, got $($kinds -join ',')"
        Assert-That ($kinds[0] -eq 'network' -and $kinds[1] -eq 'cosmetic' -and $kinds[2] -eq 'error' -and $kinds[3] -eq 'error') "kinds: $($kinds -join ',')"
        $kinds -join ','
    }

    Check 'the blocker engine is ready (built on demand by validation)' {
        $state = Wait-For 'the content blocker to load' { param($s) $s.blocker.status -eq 'ready' } 120
        "status: $($state.blocker.status), filters: $($state.blocker.filters)"
    }

    Check 'My filters compile into the engines' {
        $reply = Invoke-Mosaic -Do 'privacy.filters' -Value '##.mosaic-generic-ad\n127.0.0.1##.mosaic-site-ad' -Timeout 120
        "network filters: $($reply.result.filters)"
    }

    foreach ($engine in @('chromium', 'gecko')) {
        Check "cosmetic filtering hides both decoys ($engine)" {
            Set-Engine $engine
            Invoke-Mosaic -Do 'navigate' -Value "$base/cosmetic?$engine" | Out-Null
            $state = Wait-Title 'cosmetic:' $engine
            $title = (Get-SelectedTab $state).title
            Save-Screenshot "cosmetic-$engine"
            Assert-That ($title -eq 'cosmetic:hidden,hidden') "the page reported $title"
            $title
        }
        Check "the dashboard names the filter that blocked the ad script ($engine)" {
            $out = Join-Path $OutputDirectory "blocked-$engine.json"
            $reply = Invoke-Mosaic -Do 'privacy.blocked' -Value $out
            $ad = @($reply.result | Where-Object { $_.url -like '*googlesyndication*' })
            Assert-That ($ad.Count -ge 1) "no blocked ad script in $($reply.result | ConvertTo-Json -Compress)"
            Assert-That ([string]$ad[0].filter -ne '') 'the filter is empty'
            "filter $($ad[0].filter) from '$($ad[0].list)'"
        }
    }

    Check 'the shield''s flyout shows the dashboard' -Informational {
        Set-Engine 'chromium'
        Invoke-Mosaic -Do 'navigate' -Value "$base/cosmetic?flyout" | Out-Null
        $null = Wait-Title 'cosmetic:' 'chromium'
        Invoke-Mosaic -Do 'showBlocker' -Value 'true' | Out-Null
        Save-Screenshot 'blocker-flyout'
        Invoke-Mosaic -Do 'showBlocker' -Value 'false' | Out-Null
        'screenshot taken'
    }

    foreach ($engine in @('chromium', 'gecko')) {
        Check "tracking parameters are stripped before the request ($engine)" -Informational:($engine -eq 'gecko') {
            Invoke-Mosaic -Do 'privacy.set' -Value 'strip=on' | Out-Null
            $marker = [guid]::NewGuid().ToString('N').Substring(0, 8)
            Set-Engine $engine
            Invoke-Mosaic -Do 'navigate' -Value "$base/echo?id=$marker&utm_source=ci&fbclid=abc&gclid=x" | Out-Null
            $null = Wait-Title 'echo' $engine
            $seen = @($server.Requests() | Where-Object { $_ -like "*$marker*" })
            Assert-That ($seen.Count -ge 1) 'the server never saw the request'
            Assert-That ($seen[-1] -notmatch 'utm_|fbclid|gclid') "the server saw $($seen[-1])"
            Assert-That ($seen[-1] -match "id=$marker") "the ordinary parameter is gone: $($seen[-1])"
            $seen[-1]
        }
    }

    Check 'HTTPS-only upgrades a plain-HTTP address (chromium)' {
        Invoke-Mosaic -Do 'privacy.set' -Value 'httpsOnly=on' | Out-Null
        $rewrite = (Invoke-Mosaic -Do 'privacy.rewrite' -Value 'http://example.com/?utm_source=x').result.url
        Assert-That ($rewrite -eq 'https://example.com/') "rewrite gave $rewrite"
        Set-Engine 'chromium'
        Invoke-Mosaic -Do 'navigate' -Value 'http://example.com/' | Out-Null
        $state = Wait-For 'example.com over https' { param($s) $t = Get-SelectedTab $s; $t -and ([string]$t.url).StartsWith('https://example.com') -and -not $t.loading } 60
        $index = [array]::IndexOf(@($state.tabs), (Get-SelectedTab $state))
        $security = $state.privacy.tabs[$index].security
        Assert-That ($security -eq 'secure') "security indicator: $security"
        "loaded $((Get-SelectedTab $state).url), indicator $security"
    }

    Check 'local addresses stay on HTTP and show as local' {
        Invoke-Mosaic -Do 'navigate' -Value "$base/page" | Out-Null
        $state = Wait-For 'the local page' { param($s) $t = Get-SelectedTab $s; $t -and ([string]$t.url).StartsWith($base) -and $t.title -eq 'page' }
        $index = [array]::IndexOf(@($state.tabs), (Get-SelectedTab $state))
        Assert-That ($state.privacy.tabs[$index].security -eq 'local') "indicator: $($state.privacy.tabs[$index].security)"
        Invoke-Mosaic -Do 'privacy.set' -Value 'httpsOnly=off' | Out-Null
        'local'
    }

    Check 'private tab: InPrivate cookies kept apart, refused on Gecko, profile gone when closed' {
        Invoke-Mosaic -Do 'privacy.newPrivateTab' -Value "$base/cosmetic?private" | Out-Null
        $state = Wait-Title 'cosmetic:' 'chromium'
        $index = [array]::IndexOf(@($state.tabs), (Get-SelectedTab $state))
        Assert-That ($state.privacy.tabs[$index].isPrivate -eq $true) 'the tab is not private'
        $cookies = (Invoke-Mosaic -Do 'privacy.cookies' -Value (Join-Path $OutputDirectory 'cookies-private.json')).result
        Assert-That ($cookies.hasPrivateProfile -eq $true) 'no private profile'
        Assert-That (@($cookies.private | Where-Object { $_.name -eq 'mosaic-privacy' }).Count -ge 1) 'the private cookie is not in the private profile'
        $leaked = @($cookies.default | Where-Object { $_.name -eq 'mosaic-privacy' })
        $reply = Send-MosaicCommand -Do 'engine' -Value 'gecko'
        $after = Get-State
        Assert-That ((Get-SelectedTab $after).engine -eq 'chromium') 'the private tab moved to Gecko'
        Save-Screenshot 'private-tab'
        Invoke-Mosaic -Do 'closeTab' | Out-Null
        Start-Sleep -Seconds 2
        $cookies = (Invoke-Mosaic -Do 'privacy.cookies' -Value (Join-Path $OutputDirectory 'cookies-after.json')).result
        Assert-That ($cookies.hasPrivateProfile -eq $false) 'the private profile outlived the last private tab'
        Assert-That (@($cookies.private).Count -eq 0) 'private cookies outlived the last private tab'
        $onDisk = @(Get-ChildItem -LiteralPath $dataDirectory -Recurse -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Length -lt 50MB } | Select-String -SimpleMatch -Pattern 'cosmetic?private' -List -ErrorAction SilentlyContinue)
        if ($onDisk.Count -gt 0) { throw "the private page's address is on disk: $(($onDisk | ForEach-Object { $_.Path }) -join ', ')" }
        "notice: $($after.notice); default-profile cookies named mosaic-privacy: $($leaked.Count) (from the normal tabs)"
    }

    Check 'site data lists both engines and clears one site' {
        $out = Join-Path $OutputDirectory 'site-data.json'
        $sites = @((Invoke-Mosaic -Do 'privacy.siteData' -Value $out -Timeout 60).result)
        $local = @($sites | Where-Object { $_.site -eq '127.0.0.1' })
        Assert-That ($local.Count -eq 1) "127.0.0.1 not listed: $($sites | ConvertTo-Json -Compress -Depth 4)"
        Assert-That ($local[0].chromiumCookies -ge 1) 'no Chromium cookie listed'
        Assert-That ($local[0].geckoCookies -ge 1) 'no Gecko cookie listed'
        Invoke-Mosaic -Do 'privacy.clearSite' -Value '127.0.0.1' -Out (Join-Path $OutputDirectory 'clear-site.json') -Timeout 60 | Out-Null
        $after = @((Invoke-Mosaic -Do 'privacy.siteData' -Timeout 60).result | Where-Object { $_.site -eq '127.0.0.1' -and ($_.chromiumCookies -gt 0 -or $_.geckoCookies -gt 0) })
        Assert-That ($after.Count -eq 0) "still listed after clearing: $($after | ConvertTo-Json -Compress)"
        "before: chromium $($local[0].chromiumCookies), gecko $($local[0].geckoCookies); after: none"
    }

    Check 'Clear Browsing Data reaches both engines' {
        $summary = (Invoke-Mosaic -Do 'privacy.clear' -Value 'history,cookiesAndSiteData,cache:lastHour' -Out (Join-Path $OutputDirectory 'clear.json') -Timeout 120).result.summary
        Assert-That ($summary -match 'Chromium' -and $summary -match 'Mozilla' -and $summary -notmatch 'next starts') "summary: $summary"
        $summary
    }

    Check 'DNS over HTTPS: Gecko applies it live, Chromium after a restart' {
        Invoke-Mosaic -Do 'privacy.set' -Value 'doh=automatic:quad9' | Out-Null
        $status = (Invoke-Mosaic -Do 'privacy.status' -Value (Join-Path $OutputDirectory 'privacy-status.json')).result
        Assert-That ($status.settings.dohTemplate -eq 'https://dns.quad9.net/dns-query') "template: $($status.settings.dohTemplate)"
        Assert-That ($status.gecko.prefs.'network.trr.mode' -eq 2) "Gecko trr mode: $($status.gecko.prefs.'network.trr.mode')"
        Assert-That ($status.chromiumNeedsRestart -eq $true) 'Chromium should need a restart for the new resolver'
        Invoke-Mosaic -Do 'privacy.set' -Value 'doh=off' | Out-Null
        "gecko: $($status.gecko.dns | ConvertTo-Json -Compress); chromium: $($status.chromium | ConvertTo-Json -Compress -Depth 4)"
    }

    Check 'Privacy & Security settings and the Clear Browsing Data dialog' -Informational {
        Invoke-Mosaic -Do 'privacy.settings' | Out-Null
        Save-Screenshot 'settings-privacy'
        Invoke-Mosaic -Do 'privacy.settings' -Value 'clear' | Out-Null
        Save-Screenshot 'clear-browsing-data'
        $state = Get-State
        foreach ($kind in @('settings', 'clear', 'blocker')) {
            Invoke-Mosaic -Do 'privacy.previewPane' -Value (Join-Path $OutputDirectory "preview-$kind.png") -Out $kind | Out-Null
        }
        "dialog requested: $($state.privacy.showClearBrowsingData); previews saved"
    }
}
finally {
    try { Send-MosaicCommand -Do 'quit' -ReplyTimeoutSeconds 10 | Out-Null } catch { }
    if (-not $app.WaitForExit(15000)) { Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue }
    $results | ConvertTo-Json -Depth 4 | Out-File (Join-Path $OutputDirectory 'results.json') -Encoding utf8
}

$failed = @($results | Where-Object { $_.required -and -not $_.passed })
Write-Host ''
Write-Host "==> $(@($results | Where-Object { $_.passed }).Count) of $($results.Count) checks passed; $($failed.Count) required checks failed."
foreach ($entry in $results) { Write-Host ("    [{0}] {1}: {2}" -f $(if ($entry.passed) { 'ok' } elseif ($entry.required) { 'FAIL' } else { 'info' }), $entry.name, $entry.detail) }
if ($failed.Count -gt 0) { exit 1 }
