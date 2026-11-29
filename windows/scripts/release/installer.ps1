<#
.SYNOPSIS
    Builds Mosaic's Windows installers, Mosaic-<version>-windows-x64-setup.exe and
    Mosaic-<version>-windows-arm64-setup.exe, from the published folders (windows\publish\<rid>,
    which release.ps1 / build.ps1 produce), with Inno Setup (installer\Mosaic.iss).

.DESCRIPTION
    Uses Inno Setup's compiler (ISCC.exe) from the usual install folders or PATH; with
    -InstallInnoSetup it installs Inno Setup with Chocolatey when it is missing (as on CI).
    The installers are per user and need no administrator rights. They are not Authenticode
    signed, so SmartScreen warns on first run, as it does for the zip.

.EXAMPLE
    .\windows\scripts\release\release.ps1
    .\windows\scripts\release\installer.ps1
#>
[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string[]]$Runtime = @('win-x64', 'win-arm64'),

    [switch]$InstallInnoSetup
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$windowsRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$publishRoot = Join-Path $windowsRoot 'publish'
$script = Join-Path $windowsRoot 'installer\Mosaic.iss'
$props = New-Object System.Xml.XmlDocument
$props.Load((Join-Path $windowsRoot 'Directory.Build.props'))
$version = $props.SelectSingleNode('/Project/PropertyGroup/Version').InnerText.Trim()
if (-not $version) { throw 'No <Version> in windows\Directory.Build.props.' }

function Find-Iscc {
    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    )
    foreach ($candidate in $candidates) { if ($candidate -and (Test-Path -LiteralPath $candidate)) { return $candidate } }
    $command = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }
    return $null
}

$iscc = Find-Iscc
if (-not $iscc -and $InstallInnoSetup) {
    Write-Host '==> Installing Inno Setup (Chocolatey)'
    & choco install innosetup --yes --no-progress | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "choco install innosetup failed ($LASTEXITCODE)." }
    $iscc = Find-Iscc
}
if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) was not found. Install it from https://jrsoftware.org/isinfo.php or pass -InstallInnoSetup.' }
Write-Host "==> Inno Setup: $iscc"

foreach ($rid in $Runtime) {
    $architecture = if ($rid -eq 'win-arm64') { 'arm64' } else { 'x64' }
    $source = Join-Path $publishRoot $rid
    if (-not (Test-Path -LiteralPath (Join-Path $source 'Mosaic.exe'))) {
        throw "$source\Mosaic.exe is missing. Run release.ps1 (or build.ps1 -Runtime $rid) first."
    }
    & $iscc /Q "/DAppVersion=$version" "/DArch=$architecture" "/DSourceDir=$source" "/DOutputDir=$publishRoot" $script
    if ($LASTEXITCODE -ne 0) { throw "ISCC failed for $rid ($LASTEXITCODE)." }
    $installer = Join-Path $publishRoot "Mosaic-$version-windows-$architecture-setup.exe"
    if (-not (Test-Path -LiteralPath $installer)) { throw "ISCC did not produce $installer." }
    $hash = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
    # LF, not Set-Content's CRLF: shasum -c on macOS and Linux reads the CR as part of the name.
    [System.IO.File]::WriteAllText("$installer.sha256", ("{0}  {1}`n" -f $hash, (Split-Path -Leaf $installer)))
    Write-Host "==> $installer"
    Write-Host "    SHA-256 $hash"
}
