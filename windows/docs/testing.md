# Mosaic for Windows: end-to-end testing

The end-to-end suite drives the **published** `Mosaic.exe` through its automation pipe
(`windows/CONTRACT.md`, "Automation") on a real Windows machine or CI runner, and checks
every feature area with the same command names as the macOS app
(`Sources/Mosaic/**/*Automation*.swift`). Owner: **qa**.

- Scripts: `windows/scripts/e2e/` (Windows PowerShell 5.1, nothing to install).
- CI: `.github/workflows/windows-e2e.yml` (push to `win-next` and `win2/qa`, or run it by hand).
- Results: JUnit (`junit.xml`), JSON (`results.json`), a Markdown summary (`summary.md`, also
  shown on the run's summary page), logs, states, screenshots, the screenshot gallery, the
  accessibility reports and any crash dumps.

## Running it

```powershell
cd windows
scripts\bootstrap.ps1                    # once: Gecko engine, WebView2 check, content blocker
scripts\build.ps1 -SkipTests             # publish\win-x64\Mosaic.exe (or win-arm64)
scripts\e2e\Enable-CrashDumps.ps1        # optional, as administrator: WER LocalDumps
scripts\e2e\Run-E2E.ps1                  # everything; output in artifacts\e2e
scripts\e2e\Run-E2E.ps1 -Areas tabs,library
scripts\e2e\Run-E2E.ps1 -Tags smoke      # the subset CI runs on ARM64
scripts\e2e\Run-E2E.ps1 -Name 'cosmetic' # scenarios whose name contains the text
scripts\e2e\Run-E2E.ps1 -SelfTest        # the framework against a stand-in app (no build)
```

Exit code: `0` nothing failed, `1` a scenario failed, `2` the suite itself broke.

The run never touches your real profile: each area gets a fresh `MOSAIC_DATA_DIR` under the
output folder. It does show Mosaic's window, and the accessibility Tab walk takes the keyboard
focus, so that part only runs when `CI` is set or `MOSAIC_E2E_KEYBOARD=1`.

## How it works

| Piece | File |
| --- | --- |
| Runner (areas, options, reports, exit code) | `e2e/Run-E2E.ps1` |
| Framework: app lifecycle, pipe client, waits, pending/crash/hang classification, JUnit/JSON/Markdown | `e2e/lib/E2E.psm1` |
| Local web server (C# compiled by `Add-Type`): pages, reports, throttled/resumable downloads, echo of headers, cookies, slow pages, audio | `e2e/lib/TestServer.cs`, pages in `e2e/site/` |
| Native helpers: windows of a process, `IsHungAppWindow`, `MiniDumpWriteDump`, captures from outside, DPI | `e2e/lib/Win32.cs` |
| Accessibility: UI Automation walk, Tab walk | `e2e/lib/Accessibility.psm1` |
| Shared scenario helpers (extension fixture, Mark of the Web, "nothing on disk" search) | `e2e/lib/Fixtures.ps1` |
| Scenarios, one file per area | `e2e/scenarios/<area>.ps1` |
| Fixtures (bookmarks HTML/JSON, password CSV, macOS configuration files) | `e2e/fixtures/` |
| WER LocalDumps on/off | `e2e/Enable-CrashDumps.ps1` |
| Framework self-test (stand-in app that speaks the protocol, hangs and crashes on request) | `e2e/selftest/` |

For each area, in order (winui, shell, tabs, library, engine, downloads, privacy, passwords,
productivity, platform, canvas, system, gallery, accessibility):

1. Mosaic starts with `--mosaic-automation` on its own data folder; the runner waits for the pipe.
2. Each scenario runs. Pages come from the local test server at `http://127.0.0.1:<port>/`; a
   second site is `http://localhost:<port>/` (cross-site frames, third-party cookies). Pages
   report what they observe (an element hidden by cosmetic filtering, a filled password field,
   a dialog's answer) to `/report?token=...`, which scenarios wait for.
3. Mosaic is quit; a teardown result per area checks that it exits and leaves no Mosaic,
   `msedgewebview2.exe` or `firefox.exe` process behind.

### Pending, not failed

Areas are built in parallel, so most scenarios start out unable to run. A scenario is
**pending** (JUnit `skipped`, with the reason) when:

- Mosaic answers a command with `Unknown command "..."` (the area has not registered it), or
- `dump` has no field the scenario needs (`Require-Field`, e.g. `tabsArea`, `library`,
  `downloads`, `page`), or
- the build has no automation pipe at all (every pipe scenario pending; the
  `winui / starts and opens the automation pipe` scenario fails, as that is the winui area's job).

`summary.md` lists the missing commands and dump fields per area. A command that *is* known but
does the wrong thing fails the scenario with evidence. Nothing pending is ever reported as passed.

### Crashes and hangs

- **Crash:** Mosaic exits while a scenario runs (and the scenario did not quit or kill it on
  purpose), or a new dump appears: Windows Error Reporting LocalDumps (`Enable-CrashDumps.ps1`
  for `Mosaic.exe`, `msedgewebview2.exe`, `firefox.exe`), WebView2's Crashpad reports or Gecko
  minidumps inside the data folders. The scenario fails (`kind: crash`), the dumps are copied to
  `dumps\` and uploaded, and the next scenario gets a fresh Mosaic.
- **Hang:** a pipe command times out and Mosaic's window is hung (`IsHungAppWindow`, or no
  answer to `WM_NULL` in 5 s). A dump of the hung process is written (`dumps\hang-*.dmp`), the
  scenario fails (`kind: hang`) and Mosaic is restarted. A `quit` that does not end Mosaic in
  30 s fails the area's teardown as a hang.
- Error events from the Application log (.NET Runtime, Application Error, WER, Application
  Hang) are saved per area as `areas\<area>\events.txt`.

### Evidence

Every failure saves the state (`areas\<area>\state-failure-*.json`), a screenshot and the native
window tree (`windows-failure-*.txt`: which process's windows are where; the way to see whether
Gecko's child window covers Mosaic's UI). Scenario logs (each command sent) are in
`results.json` and in JUnit `system-out`.

### Screenshot gallery

`gallery\index.html` (CI artifact `screenshot-gallery-<arch>`): every Mosaic preset (Zen/Arc,
Chrome, Opera, Opera GX, Microsoft Edge) in light and dark, every settings category in light
and dark, key overlays (command palette, tab search, find bar, blocker and downloads popovers,
extensions, permission prompt, pop-up notice, JavaScript dialog, password save prompt, reader
view, clear browsing data, layout canvas, Gradient Studio, sidebar) and Mosaic's own pages (new
tab / Speed Dial, bookmarks, history, reading list, downloads). Taken with the app's
`screenshot` command; while that is missing, a capture of the window from outside
(`PrintWindow`, `PW_RENDERFULLCONTENT`). Items whose commands are not in the build are listed
as pending in the gallery.

### Accessibility scan

`accessibility\<surface>.md/.json` for the main window, each Mosaic preset and each settings
page. It walks the UI Automation control view (web page content inside WebView2 and Gecko is
skipped) and reports:

- **unnamed** – an interactive control (button, edit, check box, combo box, list/tab/tree/menu
  item, hyperlink, slider...) without a UI Automation `Name`;
- **notFocusable** – an enabled, on-screen interactive control that is not keyboard focusable;
- **notReached** – (Tab walk, CI only) a focusable control that pressing Tab never reached
  (controls normally reached with arrow keys inside their container are not counted).

Any finding fails the scenario; the report lists each control with its type, `AutomationId`,
class, position and path in the tree.

## Writing a scenario

```powershell
Register-Scenario -Area tabs -Name 'pin and unpin a tab' -Tags smoke -Todo 'Pin, duplicate, mute; ...' -Body {
    $null = Open-TestPage '/page?title=One' -Engine gecko -Title 'One'      # navigate and wait
    Invoke-Mosaic 'pin' | Out-Null                                           # "Unknown command" -> pending
    $null = Require-Field (Get-SelectedTab (Get-MosaicState)) 'pinned' -Owner 'tabs'
    $null = Wait-State 'pinned' { param($s) (Get-Field (Get-SelectedTab $s) 'pinned') -eq $true }
    $null = Save-Screenshot 'pinned'
}
```

Useful functions (all in `E2E.psm1` / `Fixtures.ps1`): `Invoke-Mosaic` (`-Out`, `-Extra` for
macOS commands that read more request fields, `-AllowError`), `Get-MosaicState`, `Get-Field`
(dotted paths, arrays element by element: wrap in `@()`), `Require-Field`, `Wait-State`,
`Wait-Until`, `Wait-OutputFile` (for `out` files, which macOS-style commands write later),
`Open-TestPage`, `Set-Engine`, `Reset-Tabs`, `Invoke-OnEngines` (run a check on Gecko and
Chromium and report both), `New-Token` / `Wait-Report` (page reports), `Get-TestRequests` (what
the server received, with headers), `Save-Screenshot`, `Restart-MosaicApp [-Kill]`,
`Skip-Pending`, `Find-TextInFolder`, `Get-ZoneIdentifier`.

Rules: use the macOS command and dump names; keep scripts ASCII (Windows PowerShell 5.1 reads
BOM-less scripts as ANSI); never use `$pid`, `$home`, `$input`, `$args` as variable names; write
"`${name}:`" rather than "`$name:`" in strings.

## Results by area

Updated after each run against `win-next`. "Pending" means the area's commands or dump fields
are not in `win-next` yet.

<!-- results:start -->
### x64, merged win-next with the composed shell (8934d3b, winui.shell = feature), run 46157144040

92 passed, 29 failed, 24 pending (of 145).

| Area | Passed | Failed | Pending |
| --- | ---: | ---: | ---: |
| winui | 16 | 5 | 0 |
| shell | 11 | 1 | 0 |
| tabs | 11 | 2 | 2 |
| library | 10 | 0 | 0 |
| engine | 0 | 1 | 11 |
| downloads | 6 | 3 | 0 |
| privacy | 0 | 1 | 10 |
| passwords | 5 | 4 | 1 |
| productivity | 5 | 1 | 0 |
| platform | 6 | 3 | 0 |
| canvas | 8 | 0 | 0 |
| system | 6 | 1 | 0 |
| gallery | 6 | 2 | 0 |
| accessibility | 1 | 3 | 0 |
| area-suites | 1 | 2 | 0 |

**winui**

- content blocker blocks in both engines; site exemption (failure): chromium: Timed out after 90 s waiting for: the selected tab to load http://127.0.0.1:59886/blocker.html?token=e2ed6419ac545 on chromium (title 'Mosaic Blocker Page'). Last state: engine=chromium, tabs=1, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=chro...
- Gecko is hidden while Mosaic draws over the page (failure): Check failed: Gecko is visible before settings open
- navigating again to the page already shown keeps its title (failure): chromium: Timed out after 20 s waiting for: the title reported again after loading the same URL. Last state: engine=chromium, tabs=2, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=chromium loading=False title='' url='http://127.0.0.1:59886/page?title=Same...
- a page cover hides the Gecko page (coverPage) (failure): Timed out after 30 s waiting for: Gecko page shown. Last state: engine=gecko, tabs=2, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=gecko loading=False title='Mosaic Covered' url='http://127.0.0.1:59886/page?title=Mosaic%20Covered' failure=''
- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.7952.dmp

**shell**

- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.6304.dmp

**tabs**

- session saved and restored after a restart (both engines) (crash): New crash dump(s): Mosaic.exe.1180.dmp
- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.8164.dmp

**engine**

- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.7156.dmp

**downloads**

- download in each engine: completes, file on disk, Mark of the Web (failure): Check failed: engine recorded for the download is 'gecko', expected 'chromium'.
- notification and taskbar progress state (failure): Timed out after 30 s waiting for: completed and notified. Last state: engine=gecko, tabs=2, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=gecko loading=False title='Downloads' url='mosaic://downloads' failure=''
- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.8468.dmp

**privacy**

- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.4112.dmp

**passwords**

- autofill on the login page in both engines (failure): chromium: Timed out after 90 s waiting for: the selected tab to load http://127.0.0.1:59886/login.html?expect=E2e-Fill-Secret-3&token=e2ebf6d5bfa33 on chromium (title 'Mosaic Login Page'). Last state: engine=chromium, tabs=1, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice...
- cross-origin frames are not filled (failure): chromium: Timed out after 90 s waiting for: the selected tab to load http://127.0.0.1:59886/frame-login.html?token=e2efbdda6839e on chromium (title 'Mosaic Frame Login Page'). Last state: engine=chromium, tabs=1, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: eng...
- strong password generator on a sign-up form (failure): chromium: Timed out after 90 s waiting for: the selected tab to load http://127.0.0.1:59886/signup.html?token=e2e95529e94c6 on chromium (title 'Mosaic Signup Page'). Last state: engine=chromium, tabs=1, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=chromi...
- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.6660.dmp

**productivity**

- reader view in both engines, with its controls (failure): chromium: Timed out after 90 s waiting for: the selected tab to be on chromium. Last state: engine=chromium, tabs=2, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=gecko loading=False title='The Quiet Harbour' url='http://127.0.0.1:59886/article.html' fail...

**platform**

- safe engine switching keeps the page until the other engine loads (failure): Timed out after 90 s waiting for: the slow page on Chromium. Last state: engine=chromium, tabs=1, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=chromium loading=False title='Safe Switch' url='http://127.0.0.1:59886/page?title=Safe%20Switch' failure=''
- languages for web content reach both engines (Accept-Language) (failure): chromium: Timed out after 90 s waiting for: the echo page. Last state: engine=chromium, tabs=1, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=chromium loading=False title='' url='http://127.0.0.1:59886/echo?lang=chromium' failure=''
- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.7536.dmp

**system**

- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.868.dmp

**gallery**

- key overlays and panels (failure): 1 of 16 overlay screenshots failed (see gallery\index.html)
- shell area's own gallery (shellGallery: every preset and settings page) (hang): Mosaic's window is not responding (IsHungAppWindow) during 'shellGallery'.

**accessibility**

- main window: names and keyboard access (failure): main window: 0 control(s) without a UI Automation name, 0 not keyboard-focusable, 0 not reached by Tab, 3 unnamed Tab stop(s) (see accessibility\main-window.md)
- every settings page: names and keyboard access (failure): Settings tabs: 1 control(s) without a UI Automation name, 3 not keyboard-focusable, 0 not reached by Tab, 0 unnamed Tab stop(s) (see accessibility\Settings-tabs.md)
- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.2032.dmp

**area-suites**

- passwords area: passwords.ps1 (both engines) (failure): passwords did not finish within 15 min (see areas\area-suites\passwords.log)
- downloads and system areas: their app end-to-end tests (dotnet test) (failure): dotnet-test-e2e exited with code 1:  dump  â†’ {"ok":true,"state":{"tabs":[{"engine":"gecko","url":"","title":"","loading":false,"canGoBack":false,"canGoForward":false,"geckoId":-1,"hasChromiumView":false,"blocked":0,"failure":"","selected":true}],"engine":"gecko","searchEngine":"google","address...


### ARM64 smoke subset, same commit, run 46157144040

35 passed, 11 failed, 4 pending (of 50).

| Area | Passed | Failed | Pending |
| --- | ---: | ---: | ---: |
| winui | 9 | 2 | 0 |
| shell | 3 | 1 | 0 |
| tabs | 3 | 2 | 0 |
| library | 2 | 1 | 0 |
| engine | 1 | 0 | 2 |
| downloads | 1 | 1 | 0 |
| privacy | 1 | 0 | 2 |
| passwords | 2 | 1 | 0 |
| productivity | 2 | 1 | 0 |
| platform | 3 | 0 | 0 |
| canvas | 3 | 0 | 0 |
| system | 2 | 0 | 0 |
| gallery | 2 | 1 | 0 |
| accessibility | 1 | 1 | 0 |

**winui**

- content blocker blocks in both engines; site exemption (failure): chromium: Timed out after 90 s waiting for: the selected tab to load http://127.0.0.1:50195/blocker.html?token=e2e608dcbff04 on chromium (title 'Mosaic Blocker Page'). Last state: engine=chromium, tabs=1, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=chro...
- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.10200.dmp

**shell**

- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.668.dmp

**tabs**

- session saved and restored after a restart (both engines) (crash): New crash dump(s): Mosaic.exe.4484.dmp
- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.10012.dmp

**library**

- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.9620.dmp

**downloads**

- download in each engine: completes, file on disk, Mark of the Web (failure): Check failed: engine recorded for the download is 'gecko', expected 'chromium'.

**passwords**

- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.8104.dmp

**productivity**

- reader view in both engines, with its controls (failure): chromium: Timed out after 90 s waiting for: the selected tab to be on chromium. Last state: engine=chromium, tabs=2, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=gecko loading=False title='The Quiet Harbour' url='http://127.0.0.1:50195/article.html' fail...

**gallery**

- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.4456.dmp

**accessibility**

- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.6432.dmp


### Diagnosis per area (latest run, 46157144040)

Several Chromium failures share one cause; it is described once, under winui.

- **winui**
  - *Chromium tab title stays empty when the new page has the same title as the page before* (the same URL again, or
    a page reloaded on the other engine and then navigated to a page with the same title). The scenario `navigating
    again to the page already shown keeps its title` isolates it. It also makes these fail on Chromium only: winui
    blocker, passwords autofill / cross-origin frame / generator, platform Accept-Language (`/echo` after `/echo`).
    Evidence: `areas/winui/state-timeout-the-title-reported-again-*.json` (title '' with loading false).
  - *Mosaic.exe crashes at quit* in every area, x64 and ARM64: stowed exception 0xC000027B, faulting module
    Microsoft.UI.Xaml.dll (x64) and CoreMessagingXP.dll (ARM64). WER dumps in the `crash-dumps-<arch>` artifact,
    `areas/<area>/events.txt`. Every "(teardown)" crash and "tabs / session saved and restored after a restart"
    (the restart quits first) come from this.
  - 3 unnamed focusable panes in the main window's Tab order (`accessibility/main-window.md`, Tab stops 10-12,
    between the toolbar and the tab list).
- **shell**: `showExtensions true` opens Settings > Extensions and `showExtensions false` does not close it (Settings
  then stays over the page and hides Gecko for later commands); `shellGallery` hangs the UI thread (IsHungAppWindow
  after 5 min; hang dump `dumps/hang-gallery-*.dmp`); the gallery's edge-dark shot shows light chrome although
  `layout.appearance.colorScheme` is dark (check by eye); the blocker popover (`showBlocker true`) never appears in
  the window capture. `mosaicSet radius` caps at 20 (21 gives 20).
- **tabs**: only the quit crash. (The memory-pressure scenario had a test bug in tab indices; fixed, not yet re-run.)
- **library**: all pass with the composed shell (`libraryOpen search-settings` failed with the fallback shell only).
- **engine**: not in win-next (11 pending). Against win2/engine 78f9753 (run 46152140700): the full-page screenshot is
  not taller than the visible one in Gecko (the Windows pipe forwards only do/value/out, so the macOS "full" field
  never reaches the handler); Picture in Picture not entered in Gecko; no prompt for camera in Gecko; a pop-up opened
  from a click is not allowed in either engine; Chromium let 2 pop-ups open without a gesture (3 tabs); no Gecko alert
  dialog reported; Mosaic.exe dump at quit.
- **downloads**: `download <url>` (Chromium, falling back to Gecko) records the download as Gecko; no
  `lastNotification` after a completed download with notify on; the area's own `DownloadsEndToEndTests` fails because
  `downloadsFolder` with a folder that does not exist yet is ignored (the folder stays the user's Downloads).
- **privacy**: not in win-next (10 pending).
- **passwords**: Gecko paths pass; the Chromium failures are the winui title bug. The area's own `passwords.ps1` times
  out in both engines waiting for save prompts on its two-port site (`areas/area-suites/passwords.log`), while this
  suite's save-prompt scenario passes in both engines.
- **productivity**: `reader on` in a Gecko tab, then `engine chromium`: the tab stays on Gecko.
- **platform**: `navigate` to a slow page, then `engine chromium` at once: the tab reloads the previous page on Chromium
  (the pending navigation is lost).
- **canvas**: all 8 pass with the composed shell (with the fallback shell `canvasSelect toolbar:0` selected nothing and
  `configApply` did not apply a macOS configuration). The area's own `canvas-scenario.ps1` uses
  `canvasMove home>titleBar:0`, which the app refused ("can't read"), first run.
- **system**: all pass; the area's own `SystemEndToEndTests` fails with "The pipe closed without a reply" (latest run)
  and `notifications.lastActivation.check` missing (first run).
- **accessibility**: main window 3 unnamed Tab stops; Settings > Tabs & Workspaces: the "Remember recently closed"
  NumberBox and its spin buttons are not keyboard-focusable and one button has no name. The ARM64 runner has a Windows
  set-up window in front, so the Tab walk cannot focus Mosaic there (reported, not counted).


### Earlier runs

#### x64, merged win-next 950feee (composed shell still fell back to BasicShell), run 46153093228

84 passed, 36 failed, 24 pending (of 144).

| Area | Passed | Failed | Pending |
| --- | ---: | ---: | ---: |
| winui | 16 | 4 | 0 |
| shell | 10 | 2 | 0 |
| tabs | 10 | 3 | 2 |
| library | 9 | 1 | 0 |
| engine | 0 | 1 | 11 |
| downloads | 6 | 3 | 0 |
| privacy | 0 | 1 | 10 |
| passwords | 5 | 4 | 1 |
| productivity | 4 | 2 | 0 |
| platform | 6 | 3 | 0 |
| canvas | 5 | 3 | 0 |
| system | 6 | 1 | 0 |
| gallery | 5 | 3 | 0 |
| accessibility | 2 | 2 | 0 |
| area-suites | 0 | 3 | 0 |

**winui**

- content blocker blocks in both engines; site exemption (failure): chromium: Timed out after 90 s waiting for: the selected tab to load http://127.0.0.1:62145/blocker.html?token=e2eadece132d2 on chromium (title 'Mosaic Blocker Page'). Last state: engine=chromium, tabs=1, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=chro...
- Gecko is hidden while Mosaic draws over the page (failure): Check failed: no Gecko window is visible while Settings is shown (visible: 0x20192 parent 0x501DA pid 8812 visible 'MozillaWindowClass' 'Mosaic Cover Page — Mozilla Firefox' at 32,118 size 960x570)
- navigating again to the page already shown keeps its title (failure): chromium: Timed out after 20 s waiting for: the title reported again after loading the same URL. Last state: engine=chromium, tabs=2, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=chromium loading=False title='' url='http://127.0.0.1:62145/page?title=Same...
- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.3616.dmp

**shell**

- layout export and import round trip (same JSON as macOS) (failure): Timed out after 10 s waiting for: radius 21. Last state: engine=chromium, tabs=1, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=chromium loading=False title='No Reload chromium' url='http://127.0.0.1:62145/page?title=No%20Reload%20chromium' failure=''
- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.9144.dmp

**tabs**

- session saved and restored after a restart (both engines) (crash): New crash dump(s): Mosaic.exe.6460.dmp
- sleeping tabs: inactive tabs unload, pinned exception, memory pressure (failure): Timed out after 30 s waiting for: background tabs asleep under memory pressure. Last state: engine=gecko, tabs=3, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=gecko loading=False title='Awake' url='http://127.0.0.1:62145/page?title=Awake' failure=''
- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.8020.dmp

**library**

- library pages and Search settings (failure): Timed out after 10 s waiting for: Settings > Search open. Last state: engine=gecko, tabs=4, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=gecko loading=False title='Reading List' url='mosaic://reading-list' failure=''

**engine**

- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.7804.dmp

**downloads**

- download in each engine: completes, file on disk, Mark of the Web (failure): Check failed: engine recorded for the download is 'gecko', expected 'chromium'.
- pause, resume and cancel a throttled download (failure): Timed out after 20 s waiting for: resumed and receiving. Last state: engine=gecko, tabs=1, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='Downloaded “mosaic-slow-55066b49cf.bin”', tab: engine=gecko loading=False title='' url='' failure=''
- notification and taskbar progress state (failure): Timed out after 30 s waiting for: completed and notified. Last state: engine=gecko, tabs=2, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=gecko loading=False title='Downloads' url='mosaic://downloads' failure=''

**privacy**

- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.9844.dmp

**passwords**

- autofill on the login page in both engines (failure): chromium: Timed out after 90 s waiting for: the selected tab to load http://127.0.0.1:62145/login.html?expect=E2e-Fill-Secret-3&token=e2e852b1d2d04 on chromium (title 'Mosaic Login Page'). Last state: engine=chromium, tabs=1, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice...
- cross-origin frames are not filled (failure): chromium: Timed out after 90 s waiting for: the selected tab to load http://127.0.0.1:62145/frame-login.html?token=e2e2c95284121 on chromium (title 'Mosaic Frame Login Page'). Last state: engine=chromium, tabs=1, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: eng...
- strong password generator on a sign-up form (failure): chromium: Timed out after 90 s waiting for: the selected tab to load http://127.0.0.1:62145/signup.html?token=e2e48800322e9 on chromium (title 'Mosaic Signup Page'). Last state: engine=chromium, tabs=1, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=chromi...
- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.6952.dmp

**productivity**

- reader view in both engines, with its controls (failure): chromium: Timed out after 90 s waiting for: the selected tab to be on chromium. Last state: engine=chromium, tabs=2, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=gecko loading=False title='The Quiet Harbour' url='http://127.0.0.1:62145/article.html' fail...
- Shortcuts & Gestures settings page (failure): Mosaic refused 'showShortcutsSettings ': Settings are not available yet

**platform**

- safe engine switching keeps the page until the other engine loads (failure): Timed out after 90 s waiting for: the slow page on Chromium. Last state: engine=chromium, tabs=1, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=chromium loading=False title='Safe Switch' url='http://127.0.0.1:62145/page?title=Safe%20Switch' failure=''
- languages for web content reach both engines (Accept-Language) (failure): chromium: Timed out after 90 s waiting for: the echo page. Last state: engine=chromium, tabs=1, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=chromium loading=False title='' url='http://127.0.0.1:62145/echo?lang=chromium' failure=''
- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.5148.dmp

**canvas**

- layout canvas: add, move, remove, undo, redo (failure): Timed out after 10 s waiting for: home removed. Last state: engine=gecko, tabs=1, geckoStatus=stopped, geckoAttached=False, chromiumAvailable=True, notice='', tab: engine=gecko loading=False title='Customize' url='mosaic://customize' failure=''
- layout canvas: keyboard editing (failure): Timed out after 10 s waiting for:  moved right. Last state: engine=gecko, tabs=1, geckoStatus=stopped, geckoAttached=False, chromiumAvailable=True, notice='', tab: engine=gecko loading=False title='Customize' url='mosaic://customize' failure=''
- a configuration exported by macOS imports and applies on Windows (failure): Timed out after 10 s waiting for: the macOS layout applied (compact, dark, radius 10). Last state: engine=gecko, tabs=1, geckoStatus=stopped, geckoAttached=False, chromiumAvailable=True, notice='', tab: engine=gecko loading=False title='Customize' url='mosaic://customize' failure=''

**system**

- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.5128.dmp

**gallery**

- every Mosaic preset, light and dark (failure): Timed out after 90 s waiting for: the selected tab to load http://127.0.0.1:62145/article.html on chromium (title 'The Quiet Harbour'). Last state: engine=chromium, tabs=1, geckoStatus=stopped, geckoAttached=False, chromiumAvailable=True, notice='', tab: engine=chromium loading=False title='' url...
- key overlays and panels (failure): 4 of 16 overlay screenshots failed (see gallery\index.html)
- shell area's own gallery (shellGallery: every preset and settings page) (failure): Mosaic refused 'shellGallery D:\a\Mosaic-browser\Mosaic-browser\windows\artifacts\e2e-x64\gallery\shellGallery': The shell is not showing.

**accessibility**

- main window: names and keyboard access (failure): main window: 0 control(s) without a UI Automation name, 0 not keyboard-focusable, 0 not reached by Tab, 3 unnamed Tab stop(s) (see accessibility\main-window.md)
- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.6088.dmp

**area-suites**

- passwords area: passwords.ps1 (both engines) (failure): passwords did not finish within 15 min (see areas\area-suites\passwords.log)
- canvas area: canvas-scenario.ps1 (failure): canvas exited with code 1:   FAIL  canvasMove home>titleBar:0 failed: {"ok":false,"error":"Automation: can\u2019t read \u201Chome\u003EtitleBar:0\u201D."} / 1 canvas check(s) failed. (see areas\area-suites\canvas.log)
- downloads and system areas: their app end-to-end tests (dotnet test) (failure): dotnet-test-e2e exited with code 1:    Assert.Equal() Failure: Strings differ / Failed!  - Failed:     2, Passed:     0, Skipped:     0, Total:     2, Duration: 12 s - Mosaic.Core.Tests.dll (net10.0) / [xUnit.net 00:00:03.32]     Mosaic.Core.Tests.WindowsIntegration.SystemEndToEndTests.SystemArea...


#### ARM64 smoke subset, merged win-next (commit 950feee), run 46153093228

32 passed, 13 failed, 4 pending (of 49).

| Area | Passed | Failed | Pending |
| --- | ---: | ---: | ---: |
| winui | 8 | 2 | 0 |
| shell | 3 | 1 | 0 |
| tabs | 3 | 2 | 0 |
| library | 2 | 1 | 0 |
| engine | 1 | 0 | 2 |
| downloads | 1 | 1 | 0 |
| privacy | 1 | 0 | 2 |
| passwords | 2 | 1 | 0 |
| productivity | 1 | 2 | 0 |
| platform | 3 | 0 | 0 |
| canvas | 2 | 1 | 0 |
| system | 2 | 0 | 0 |
| gallery | 2 | 1 | 0 |
| accessibility | 1 | 1 | 0 |

**winui**

- content blocker blocks in both engines; site exemption (failure): chromium: Timed out after 90 s waiting for: the selected tab to load http://127.0.0.1:64146/blocker.html?token=e2e88fcad3a78 on chromium (title 'Mosaic Blocker Page'). Last state: engine=chromium, tabs=1, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=chro...
- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.6604.dmp

**shell**

- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.9676.dmp

**tabs**

- session saved and restored after a restart (both engines) (crash): New crash dump(s): Mosaic.exe.5452.dmp
- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.4028.dmp

**library**

- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.11092.dmp

**downloads**

- download in each engine: completes, file on disk, Mark of the Web (failure): Check failed: engine recorded for the download is 'gecko', expected 'chromium'.

**passwords**

- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.5300.dmp

**productivity**

- reader view in both engines, with its controls (failure): chromium: Timed out after 90 s waiting for: the selected tab to load http://127.0.0.1:64146/article.html on chromium (title 'The Quiet Harbour'). Last state: engine=chromium, tabs=2, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=chromium loading=False tit...
- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.3692.dmp

**canvas**

- layout canvas: add, move, remove, undo, redo (failure): Timed out after 10 s waiting for: home removed. Last state: engine=gecko, tabs=1, geckoStatus=stopped, geckoAttached=False, chromiumAvailable=True, notice='', tab: engine=gecko loading=False title='Customize' url='mosaic://customize' failure=''

**gallery**

- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.7668.dmp

**accessibility**

- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.10520.dmp


#### engine area only, app from win2/engine 78f9753 (dispatched by the integrator), run 46152140700, x64

1 passed, 11 failed, 0 pending (of 12).

| Area | Passed | Failed | Pending |
| --- | ---: | ---: | ---: |
| engine | 1 | 11 | 0 |

**engine**

- find in page: matches, next, case, close (failure): chromium: Timed out after 90 s waiting for: the selected tab to load http://127.0.0.1:64204/find.html on chromium (title 'Mosaic Find Page'). Last state: engine=chromium, tabs=1, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=chromium loading=False title='...
- save as PDF (failure): chromium: Timed out after 90 s waiting for: the selected tab to load http://127.0.0.1:64204/article.html on chromium (title 'The Quiet Harbour'). Last state: engine=chromium, tabs=1, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=chromium loading=False tit...
- page screenshots: visible area and full page (failure): gecko: Check failed: the full-page screenshot is taller than the visible area / chromium: Timed out after 90 s waiting for: the selected tab to load http://127.0.0.1:64204/long.html on chromium (title 'Mosaic Long Page'). Last state: engine=chromium, tabs=1, geckoStatus=running, geckoAttached=Tru...
- mute a page (failure): chromium: Timed out after 90 s waiting for: the selected tab to load http://127.0.0.1:64204/media.html?autoplay=1 on chromium (title 'Mosaic Audio Page'). Last state: engine=chromium, tabs=1, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=chromium loading=...
- Picture in Picture and page full screen (failure): gecko: Timed out after 30 s waiting for: the video to enter Picture in Picture. / chromium: Timed out after 90 s waiting for: the selected tab to load http://127.0.0.1:64204/video.html?token=e2e6d572dd2ff on chromium (title 'Mosaic Video Page'). Last state: engine=chromium, tabs=1, geckoStatus=ru...
- Mosaic's own permission prompt: block, remembered per site (failure): chromium: Timed out after 90 s waiting for: the selected tab to load http://127.0.0.1:64204/permissions.html?ask=geolocation&token=e2e8b572f0653 on chromium (title 'Mosaic Permissions Page'). Last state: engine=chromium, tabs=1, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, not...
- permission prompts for notifications, camera, microphone, clipboard (failure): gecko: Timed out after 30 s waiting for: a prompt for camera. Last state: engine=gecko, tabs=1, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=gecko loading=False title='Mosaic Permissions Page' url='http://127.0.0.1:64204/permissions.html?ask=camera&auto=...
- pop-up blocking with a notice (failure): gecko: Timed out after 30 s waiting for: a pop-up opened from a click to be allowed. / chromium: Check failed: tabs (nothing opened without a gesture) is '3', expected '1'.
- JavaScript dialogs: alert, confirm, prompt (failure): gecko: Timed out after 30 s waiting for: a alert dialog. Last state: engine=gecko, tabs=3, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=gecko loading=False title='Mosaic Dialogs Page' url='http://127.0.0.1:64204/dialogs.html?kind=alert&token=e2e0b0bb57cc...
- developer tools open (failure): Timed out after 90 s waiting for: the selected tab to load http://127.0.0.1:64204/page?title=DevTools%20Page on chromium (title 'DevTools Page'). Last state: engine=chromium, tabs=3, geckoStatus=running, geckoAttached=True, chromiumAvailable=True, notice='', tab: engine=chromium loading=True titl...
- (teardown) quits cleanly, no processes left (crash): New crash dump(s) at quit: Mosaic.exe.7920.dmp



<!-- results:end -->
