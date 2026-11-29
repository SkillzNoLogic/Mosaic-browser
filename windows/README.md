# Mosaic for Windows

The Windows version of [Mosaic](../README.md), the two-engine web browser: C# and .NET 10 with a
**WinUI 3** (Windows App SDK) interface, for Windows 10 and 11 on **x64 and ARM64**.

- **Two real rendering engines, one window.** Every tab runs on **Mozilla (Gecko)**, a private
  Firefox ESR embedded as a child window, or **Chromium (Blink)**, through WebView2. Switch a
  tab's engine from the toolbar; the page stays until the other engine has loaded it.
- **Mosaics.** The same presets as macOS (Zen/Arc, Chrome, Opera, Opera GX) plus a Windows-only
  **Microsoft Edge** Mosaic with horizontal and vertical tabs. Switching is instant, with no page
  reload. A drag-and-drop layout editor, the Gradient Studio and named configurations share
  macOS's file formats, so layouts move between the two platforms.
- **Settings inside the window**, all 14 categories, searchable.
- **Everything the macOS app does:** workspaces, tab groups, sessions and crash recovery, sleeping
  tabs; bookmarks, history, reading list, custom search engines; downloads with Mark of the Web
  and Free Download Manager hand-off; passwords encrypted with DPAPI and revealed behind Windows
  Hello; private tabs; uBlock Origin's engine built in (network and cosmetic filtering, My filters,
  a per-page dashboard); HTTPS-only, tracking-parameter stripping, DNS-over-HTTPS; find, zoom,
  print/PDF, screenshots, permission prompts, pop-up blocking; command palette (Ctrl+K),
  customisable shortcuts, reader view, Speed Dial; Chrome extensions on Gecko; in-app Firefox ESR
  install with signature checks; automatic updates signed with Mosaic's release key.
- **Windows integration:** Mica and Acrylic with solid fallbacks, Fluent icons (Segoe Fluent
  Icons, Segoe MDL2 Assets on Windows 10), title bar with Snap Layouts, default-browser
  registration, notifications, jump list, taskbar progress, native menus, drag and drop.

**Status: preview.** Every feature above has been run on
GitHub's Windows runners (x64 and ARM64) through Mosaic's automation pipe, with screenshots; the
checklist with the evidence for each item is [`To Do.md`](To%20Do.md). What has not been tried
by a person at a Windows PC (Windows Hello, real notifications, mouse drags, Snap Layouts, the
Default apps flow) is listed under [Known limitations](#known-limitations).

## Build and run

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download) and [Node.js](https://nodejs.org/)
(for esbuild, which bundles the content blocker). Visual Studio is optional. Scripts run in the
Windows PowerShell 5.1 that ships with Windows.

```powershell
cd windows
scripts\bootstrap.ps1                 # once: content blocker; checks for WebView2
scripts\build.ps1 -Runtime win-x64    # unit tests, then a self-contained publish\win-x64\
publish\win-x64\Mosaic.exe
```

`-Runtime win-arm64` builds for ARM64 (either can be built on either machine); `-Zip` also makes a
zip. The published app is self-contained: the PC needs neither .NET nor the Windows App SDK
runtime. Mosaic installs the Gecko engine itself from Settings › Engine (Firefox ESR from Mozilla,
Authenticode-checked, unpacked into `%LOCALAPPDATA%\Mosaic\Engines\Firefox`, nothing written to
the registry); until then it browses with Chromium.

**Building on a Mac or Linux.** The interface is written in C# code rather than XAML markup, so
the whole solution compiles anywhere (`dotnet build windows/Mosaic.slnx`) and the unit tests run
anywhere (`dotnet test windows/tests/Mosaic.Core.Tests`). The Windows-only packaging steps run on
Windows.

## How it works

```
Mosaic.exe (WinUI 3, C#)
 ├─ Shell: composed from a Mosaic layout (regions × components) ─ Features/<area> plug in via FeatureMounts
 ├─ BrowserModel (Mosaic.Core, plain net10.0, unit-tested on any OS)
 │   ├─ Chromium tab ─► WinUI WebView2 (one shared environment; blocker via WebResourceRequested, V8 runs uBO)
 │   └─ Gecko tab ───► GeckoEngine ─► remote debugging (loopback) ─► Resources/gecko/agent.sys.mjs
 └─ Gecko's window is a Win32 child of Mosaic's, kept on the page area and hidden while Mosaic draws over it
```

- **One Gecko agent for both platforms.** The Firefox-side code is the repository's
  `Resources/gecko`, shared byte for byte with macOS; Windows-only behaviour is guarded in it.
- **Feature areas** live in `src/Mosaic.Core/<Area>` (logic) and `src/Mosaic.App/Features/<Area>`
  (WinUI views). They register settings pages, toolbar components, overlays, `mosaic://` pages,
  automation commands and startup hooks through `FeatureMounts` and `AutomationRegistry`, so no
  area edits another's files. `AGENTS.md` describes how the parallel work was organised.
- **Data** is in `%LOCALAPPDATA%\Mosaic` (`MOSAIC_DATA_DIR` for an isolated profile). Formats match
  macOS: layouts, configurations, bookmarks, sessions, filters, password CSV.

## Performance

Measured on GitHub's runners, not assumed; budgets in `perf-budgets.json` fail the build when
exceeded, and `docs/performance.md` has the method and the numbers. Highlights: ReadyToRun
publishing; the blocker's V8 engine is built only when a Chromium tab needs it (about 50 MB for
Mosaic.exe in a Gecko-only session); the first Gecko page loads while the blocker compiles its
lists, with requests held until it is ready so the page is still filtered; parts of the shell
not visible at start are built on first use.

## Scripted checks

- `scripts/smoke.ps1`: both engines, extensions, the blocker, the composed shell (fails if it falls
  back), single instance, clean quit, on x64 and ARM64 (`.github/workflows/windows.yml`).
- `scripts/e2e/Run-E2E.ps1`: scenarios for every area, a screenshot gallery of every Mosaic and
  settings page in light and dark, crash and hang detection with dumps, and a UI Automation
  accessibility scan (`.github/workflows/windows-e2e.yml`, `docs/testing.md`).
- `scripts/perf/`: startup, memory and idle CPU (`.github/workflows/windows-perf.yml`).
- Automation: start Mosaic with `--mosaic-automation`; the named pipe `\\.\pipe\mosaic-automation`
  takes one JSON line per request, with the macOS command names (`CONTRACT.md`).

## Releasing

The **Windows release** workflow (`.github/workflows/windows-release.yml`) builds, from
`<Version>` in `Directory.Build.props`:

- `Mosaic-<version>-windows-x64.zip` and `-arm64.zip`, which the in-app updater installs
  (`scripts/release/release.ps1`), and
- `Mosaic-<version>-windows-x64-setup.exe` and `-arm64-setup.exe`, the installers
  (`scripts/release/installer.ps1`, Inno Setup, `installer/Mosaic.iss`),

then installs each installer on its own architecture, smoke-tests the installed Mosaic, installs
over it and uninstalls it. Sign the zips on the release Mac with
`swift Scripts/sign-update.swift <zips>` (the same Ed25519 key as macOS) and attach the zips,
their `.sig` files, the installers and the `.sha256` files to the same `v<version>` GitHub release
as the macOS assets; the in-app updater installs only signed zips.

## Installing

Download `Mosaic-<version>-windows-x64-setup.exe` (or `-arm64-setup.exe` for ARM PCs) from the
[latest release](https://github.com/SkillzNoLogic/Mosaic-browser/releases/latest) and run it. It
installs for your account only, into `%LOCALAPPDATA%\Programs\Mosaic`, with no administrator
prompt, and adds Mosaic to the Start menu and Installed apps. Mosaic then updates itself from
Settings › About & Updates. Uninstalling asks whether to delete your data too
(`%LOCALAPPDATA%\Mosaic`). The zips are the same app without an installer: extract one to a folder
you own and run `Mosaic.exe`.

## Known limitations

- **Not yet tried by a person:** Windows Hello for revealing passwords, real toast notifications,
  choosing Mosaic in Settings › Default apps, real mouse drags (tabs, layout editor, bookmarks),
  Snap Layouts and window dragging, Gecko's file picker parent window, mixed-DPI monitors,
  Windows 10 and transparency-off fallbacks. On CI these run through automation instead.
- **Gecko** is a separate process: only one Gecko page is visible at a time (no split view, one
  window), and with a Gecko page open Firefox uses a noticeable share of a CPU core even when idle
  (Mosaic's own polling is slow when idle; the rest is inside Firefox and is still being
  investigated). Private tabs are Chromium-only, as on macOS.
- **Chromium (WebView2)** find and zoom work inside the page (WinUI's WebView2 has no find or zoom
  API); a Chromium tab loses its back/forward history when it is put to sleep; a language change
  applies after a restart.
- **Extensions** run on Gecko only; their popups open as a tab.
- **Not signed** with an Authenticode certificate yet, so SmartScreen warns on first run.

## Third-party software

- **Microsoft Edge WebView2** and the **Windows App SDK** (Microsoft licences).
- **Firefox ESR** (MPL 2.0), downloaded unmodified from Mozilla and run as a separate program.
- **uBlock Origin**'s filtering engine (GPL v3), run in Microsoft ClearScript V8 for Chromium tabs
  and inside Gecko for Mozilla tabs; filter lists under their own licences.
- **Readability.js** 0.6.0 (Apache 2.0) for Chromium reader view.
- **Microsoft.Data.Sqlite** / SQLitePCLRaw (MIT, SQLite public domain); **BouncyCastle**
  (MIT) for Ed25519 update signatures.

Mosaic itself is licensed under the GNU GPL v3 or later (`../LICENSE`).
