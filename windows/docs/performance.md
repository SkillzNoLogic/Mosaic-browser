# Mosaic for Windows: performance

"x64 and ARM64; low memory; fast startup; measured, not assumed" (`docs/windows-later.md`).
This page says how Mosaic is measured, what was measured, and what fails the build.

## The numbers

Integrated app: `win-next` 1de0d50 (winui M1, shell, system, tabs with session restore, library,
downloads, passwords, productivity, platform, canvas) plus perf. Run
[46151810004](https://github.com/SkillzNoLogic/Mosaic-browser/actions/runs/46151810004),
2026-11-28, published **without** ReadyToRun (the build at the time; ReadyToRun's effect is in
"Publish settings" and in the run after it, below). Medians (p90 in brackets), milliseconds and
MB. The v0.1 WPF app (`src/Mosaic.App.Wpf`, same engines, measured the same way in run
46137779687) is given as a reference.

| | x64 | v0.1 WPF x64 | ARM64 | v0.1 WPF ARM64 |
| --- | ---: | ---: | ---: | ---: |
| Runner CPU, 4 logical processors, 16 GB | AMD EPYC 7763 | AMD EPYC 9V74 | Cobalt 100 | Cobalt 100 |
| **Warm start**: window shown | 815 (858) | 569 | 665 (706) | 657 |
| warm: runtime start → `main` | 95 | | 82 | |
| warm: start-up hooks begin (`modelReady`) | 909 | | 715 | |
| warm: **first frame** (`firstFrame`) | 1406 (1513) | | 1066 (1295) | |
| warm: Gecko running (`geckoReady`) | 2472 | | 2125 | |
| warm: **first page, Gecko** (session restore) | 6223 (6768) | | 4402 (5079) | |
| warm: first page, Chromium | 1925 (2994) | | 2534 (3039) | |
| page load, Chromium (navigation start → loaded) | 673 | 446 | 1593 | 489 |
| **Cold start** (file cache emptied): window shown | 1978 (2056) | 1115 | 2218 (3328) | 1526 |
| cold: first frame | 2824 | | 3129 | |
| cold: first page, Gecko | 7984 | | 7370 | |
| **First run** (empty data folder): window shown | 771 (957) | 947 | 753 (1940) | 1570 |
| first run: first page, Gecko (address on the command line) | 6132 | | 5684 | |
| quit → exit, Gecko / Chromium | 1731 / 1271 | 264 / 87 | 504 / 1338 | 351 / 107 |
| **Memory, 1 Gecko page** (private working set, all processes) | 640 | 651 | 621 | 628 |
| … of which Mosaic.exe / Firefox | 282 / 356 | 294 / 356 | 261 / 358 | 252 / 375 |
| commit, 1 Gecko page | 815 | 824 | 833 | 809 |
| **Memory, 1 Chromium page** | 344 | 353 | 340 | 318 |
| … of which Mosaic.exe / WebView2 | 275 / 69 | 287 / 67 | 274 / 66 | 252 / 66 |
| **10 Gecko tabs** / per extra tab | 757 / 13.0 | 772 / 13.5 | 694 / 8.2 | 801 / 19.2 |
| **10 Chromium tabs** / per extra tab | 570 / 25.0 | 559 / 22.9 | 508 / 18.7 | 510 / 21.4 |
| **Sleeping tabs** (9 background tabs unloaded): Gecko | 681 (−76) | n/a | 608 (−86) | n/a |
| Sleeping tabs: Chromium | 377 (−193) | n/a | 292 (−217) | n/a |
| **Idle CPU**, 1 Gecko page (% of one core) | **34.8** | 24.2 | **51.2** | 59.9 |
| Idle CPU, 1 Chromium page | 0.9 | 0.3 | 0.3 | 0.1 |
| App size (self-contained) | 283 MB, 546 files | 226 MB | 293 MB | 235 MB |

Mosaic.exe after the memory runs (x64, from `dump.performance`): 60 MB managed heap,
10,700 methods JIT-compiled taking 4.1 s of CPU (ARM64: 10,580 methods, 2.6 s), 36 threads.

Runner hardware varies between runs on x64 (AMD EPYC 7763 and 9V74 were both seen): the same
JIT build's warm window time was 815 ms on one and 615 ms on the other. Compare numbers from one
job, or allow for this (the budgets do).


## How it is measured

Everything runs on GitHub's hosted runners, on every push to `win-next` and `win2/perf` and on
request (`.github/workflows/windows-perf.yml`):

| | x64 | ARM64 |
| --- | --- | --- |
| Runner | `windows-latest` (Windows Server 2025) | `windows-11-arm` (Windows 11) |
| Build | `scripts/build.ps1 -Runtime win-x64` | `scripts/build.ps1 -Runtime win-arm64` |
| Gecko | Firefox ESR x64 from `bootstrap.ps1` | Firefox ESR ARM64 from `bootstrap.ps1` |

Both builds are native (no emulation; the harness notes it if the app's PE machine differs from
the machine's). The harness is `windows/scripts/perf/run-perf.ps1` (Windows PowerShell 5.1, no
dependencies); run it on any PC after `build.ps1` and `bootstrap.ps1`:

```powershell
.\windows\scripts\perf\run-perf.ps1                      # everything, ~15 min
.\windows\scripts\perf\run-perf.ps1 -Scenario startup -WarmIterations 10
.\windows\scripts\perf\check-budgets.ps1                 # against windows\perf-budgets.json
```

Every launch gets its own data folder (`MOSAIC_DATA_DIR`), `--mosaic-automation` (so the
harness can drive and quit it) and `MOSAIC_STARTUP_TRACE=<file>`, which makes the app write
its `StartupTrace` marks to that file as they happen. Test pages come from a local web server
in the harness (`/page/<n>`: ~60 KB of text, ~600 elements, an inline SVG, a 200-row table built
by script once; no timers or network), so no number depends on the Internet.

### Start-up

| Scenario | What it is |
| --- | --- |
| `firstRun` | empty data folder: the first launch on a PC (profiles are created) |
| `cold` | existing data folder, **Windows' file cache emptied first** (modified list flushed, standby list purged through `NtSetSystemInformation`, which needs an elevated process; CI is): as after a reboot |
| `warm` | existing data folder, files cached: an everyday launch |
| `warmChromium` | as `warm`, with Chromium as the engine for new tabs |

For each launch:

- **`windowShownMs`**, measured from outside the app: from the process creation time
  Windows records (`GetProcessTimes`) to the moment a top-level window of the process is
  visible, not owned, non-empty and **no longer cloaked by DWM** (a WinUI window stays cloaked
  until its first frame is composed), polled every millisecond with
  `GetSystemTimePreciseAsFileTime`.
- **StartupTrace marks**, measured inside the app from the same origin (the process creation
  time), so the runtime's own start-up is included: `main`, `appLaunched`, `windowCreated`,
  `windowActivated`, `firstFrame`, `modelReady`, `geckoReady`, `chromiumReady`,
  `automationReady`, `firstNavigationStarted`, `firstNavigationCompleted`.
- **`firstPageMs`**: process creation to `firstNavigationCompleted`, when the page came by
  itself: on the first run from the address on the command line, on cold and warm launches from
  session restore (the seed launch left the test page open, so every launch restores the same
  single tab). If nothing loads within 3 s the harness asks for the page with `navigate` (in
  place) and reports only **`pageLoadMs`** (`firstNavigationCompleted −
  firstNavigationStarted`, both in-app; timed through `dump` for a build without marks).
- **`exitMs`**: "quit" to process exit.

Each metric is reported with n, median, p90 (nearest rank), min, max, mean and the samples.

### Memory and CPU

One launch per engine per iteration: load one test page, wait 10 s, measure; measure CPU for
30 s of doing nothing; open 9 more test pages (10 tabs), wait 10 s, measure; send the tabs
area's `unloadBackground` (sleeping tabs), wait 10 s, measure.

"Memory" is summed over **every process of the run**: Mosaic, its `msedgewebview2.exe` tree,
the private Firefox and its content processes (Gecko's tree is rooted at the PID the app reports
and at any engine process whose command line names the run's data folder, as Firefox's launcher
can cut it off from Mosaic's tree). Per group (`mosaic`, `webview2`, `gecko`, `other`) and in
total:

- **private working set** (`PROCESS_MEMORY_COUNTERS_EX2.PrivateWorkingSetSize`): RAM the run
  holds for itself; Task Manager's "Memory" column. This is the number budgets use.
- **commit** (`PrivateUsage`): private memory promised, in RAM or the page file.

Each memory figure is the median of three samples two seconds apart. Idle CPU is the kernel +
user time of all the run's processes over the interval, as a percentage of one core.

### In the app: `StartupTrace`

`Mosaic.Core.Performance.StartupTrace.Mark(name)` costs a timestamp and a short lock; only the
first mark of a name counts. The process start time is looked up only when the marks are read.
The marks are in the automation `dump` as `performance` (with process facts: managed heap, GC
counts, JIT-compiled methods and JIT time, working set, threads, handles; and runtime facts:
TieredPGO, InvariantGlobalization, server GC). The perf area places the marks it can without
touching other areas' files: `main` (Mosaic.App's module initializer, which runs just before
`Program.Main`), and from the `FeatureMounts.Startup` hook: `modelReady`, `windowActivated`,
`firstFrame` (first `CompositionTarget.Rendering`, then unsubscribed), `firstNavigation*` and
`geckoReady` (`StartupProbe`, from the model's events, dropped once marked). The rest need a line
in the winui area's files (see "Call sites").

## Budgets

`windows/perf-budgets.json`, per architecture. Each key is a metric of `results.json`;
`statistic` is `median` (default), `p90`, `min`, `max` or `mean`; the build fails when the
statistic exceeds `max`. `metric#p90` puts a second budget on the same metric. A metric a run
did not produce is "not measured" and fails only with `"required": true`.

**How the numbers are chosen.** From the CI baseline (median of the runs named in
`measuredIn`): time budgets are the baseline + 30 % (rounded up to 50 ms), at least
baseline + 150 ms, because hosted runners vary by 10–30 % between runs (different x64 CPUs);
memory budgets baseline + 20 %, rounded up to 10 MB; idle CPU with Chromium an absolute 3 % of
one core; idle CPU with Gecko baseline + 30 % for now (a known regression, below: lower it to 5
once fixed).

**How to change a budget.**

1. A regression you accept, or an improvement you want to lock in: run the workflow
   (Actions › Windows performance › Run workflow, or push), download `perf-x64` and
   `perf-arm64`, and read `results.json` → `metrics`.
2. Edit `windows/perf-budgets.json` with the rule above, set `baseline` and `measuredIn` (the
   run id), and say why in the commit message.
3. New metric: add a key for both architectures. Removing a budget needs the same care as
   raising one.

Run `check-budgets.ps1 -Results <results.json>` locally to see the table CI prints.

## Publish settings

Measured by the `publish-settings` job (run 46151810004, same commit, each variant published
self-contained and launched 2× first run, 3× cold, 7× warm on one runner; change against `jit`):

| x64 (EPYC 9V74) | size | cold: window | cold: first frame | warm: window | warm: first frame | warm: first Gecko page |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| jit (no ReadyToRun) | 283 MB | 1539 | 2143 | 615 | 1074 | 4656 |
| **ReadyToRun** | 340 MB | 1298 (−16 %) | 1747 (−18 %) | 376 (−39 %) | 649 (−40 %) | 4361 (−6 %) |
| ReadyToRun composite | 370 MB | 1570 (+2 %) | 1905 (−11 %) | 327 (−47 %) | 521 (−52 %) | 4245 (−9 %) |
| ReadyToRun + InvariantGlobalization | 340 MB | 1074 (−30 %) | 1573 (−27 %) | 366 (−41 %) | 637 (−41 %) | 4293 (−8 %) |
| ReadyToRun + TieredPGO off | 340 MB | 1064 (−31 %) | 1529 (−29 %) | 381 (−38 %) | 655 (−39 %) | 4341 (−7 %) |
| ReadyToRun + trimmed (partial) | 234 MB | crashes at start-up (0xC000027B in Microsoft.UI.Xaml.dll) | | | | |

| ARM64 (Cobalt 100) | size | cold: window | cold: first frame | warm: window | warm: first frame | warm: first Gecko page |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| jit | 293 MB | 2922 | 3706 | 574 | 930 | 4180 |
| **ReadyToRun** | 363 MB | 2021 (−31 %) | 2794 (−25 %) | 381 (−34 %) | 613 (−34 %) | 3925 (−6 %) |
| ReadyToRun composite | 401 MB | 1764 (−40 %) | 2529 (−32 %) | 349 (−39 %) | 537 (−42 %) | 3631 (−13 %) |
| ReadyToRun + InvariantGlobalization | 363 MB | 1880 (−36 %) | 2635 (−29 %) | 383 (−33 %) | 608 (−35 %) | 3718 (−11 %) |
| ReadyToRun + TieredPGO off | 363 MB | 1891 (−35 %) | 2600 (−30 %) | 381 (−34 %) | 607 (−35 %) | 3916 (−6 %) |
| ReadyToRun + trimmed (partial) | 243 MB | crashes at start-up | | | | |

Decisions (`src/Mosaic.App/Mosaic.App.csproj`, `PublishReadyToRun=true` whenever a runtime is
given, i.e. every publish):

- **ReadyToRun: adopted.** The biggest single gain: the first frame of a warm start comes
  ~400 ms sooner on x64 and ~320 ms on ARM64, for +56/+69 MB on disk. Without it the JIT
  compiles ~10,700 methods (4 s of CPU) in a session.
- **Composite ReadyToRun: not adopted.** A further ~130 ms on warm first frame, but +30–40 MB
  more and no consistent cold-start gain on x64 (+2 %). Worth re-measuring once start-up work is
  smaller.
- **TieredPGO off: no effect** beyond run-to-run noise on warm starts (the cold differences come
  from the cold runs' own spread, n = 3); the default stays.
- **InvariantGlobalization: not adopted.** No warm gain beyond noise, and it would make dates,
  numbers, sorting and casing culture-blind for every language Mosaic supports (and IDN host
  names rely on ICU).
- **Trimming: not viable yet.** −106 MB, but the trimmed app crashes before its first frame:
  WinUI's XAML type information and CsWinRT projections (and ClearScript's host objects) are
  reached by reflection. It needs trimming roots (and a passing smoke test) before it can be
  reconsidered.

Re-run: Actions › Windows performance › Run workflow, tick *publish_settings*.


## Regressions and findings, by area

Concrete, from the runs above (x64 / ARM64 medians unless stated). Each is reported to the
integrator for the owning area.

1. **Gecko idle CPU: 34.8 % / 51.2 % of one core with one page open and nothing happening**
   (v0.1 WPF: 24 % / 60 %; Chromium: 0.9 % / 0.3 %). All of it is the main `firefox.exe`
   (33.9 % / 50.4 %; Mosaic.exe 0.9 %). `GeckoEngine.PollInterval` is 200 ms: the agent's
   `state()` is evaluated over the remote debugging protocol five times a second forever. This
   breaks "no timers faster than once a second while nothing is happening" and costs battery.
   **winui** (`Mosaic.Core/Gecko/GeckoEngine.cs`) with the shared agent: poll fast only while a
   tab loads or just after input, back off to ≥ 1 s when idle, or let the agent push events.
2. **The first Gecko page waits ~3.7 s after Gecko is running** (warm: `geckoReady` 2472 ms,
   page loaded 6223 ms; ARM64 2125 → 4402 ms) for a 60 KB local page; the same page loads in
   0.67 s in Chromium. `GeckoEngine.StartAsync` includes `OnStarted`, which the model sets to
   `Blocker.ConfigureGeckoAsync()` (uBlock Origin's engine compiling every filter list inside
   Gecko) and then loading all extensions, and the first page waits for both. **privacy**
   (`ContentBlocker.ConfigureGeckoAsync`, agent `configureBlocker`) and **winui** (model): load
   a serialized engine (uBO "selfie") instead of recompiling the lists each start, or start the
   page in parallel and hold only its network requests until the filter is ready; load
   extensions after the first page.
3. **Quit takes 1.3–1.7 s, and most quits crash.** quit → exit: 1731 ms (Gecko) / 1271 ms
   (Chromium) on x64, 504 / 1338 ms on ARM64; v0.1 WPF: 264 / 87 ms. The Application log has
   **22 crashes on x64 and 10 on ARM64 (0xC000027B, stowed exception, in Microsoft.UI.Xaml.dll or
   CoreMessagingXP.dll)**, one at the end of every warm, cold and Chromium launch and none after
   first runs or Gecko memory runs. **winui** (shut-down order of the window, dispatcher and
   engines); also **platform**, whose `Closed` handler blocks the UI thread for up to 1 s
   (`platform.Store.FlushAsync().Wait(TimeSpan.FromSeconds(1))`), and **downloads/tabs**, whose
   `Closed` handlers flush synchronously. The harness now records every launch's exit code.
4. **~500 ms of UI-thread work between the start-up hooks and the first frame.** The window
   itself is shown about as early as v0.1's (same runner CPU: x64 EPYC 9V74 615 vs 569 ms
   without ReadyToRun; ARM64 665 vs 657 ms), but the first frame of Mosaic's content comes
   ~500 ms after the hooks begin (warm `modelReady` → `firstFrame`: x64 909 → 1406 ms, ARM64
   715 → 1066 ms): the areas' start-up hooks and the composed shell run on the UI thread before
   WinUI can draw. Of the warm start, ~95 ms is the runtime before `main`. It cannot be split per
   area yet: **winui**, please time each hook (call sites, below). ReadyToRun (now on) takes ~40 %
   off all of it.
5. **Session restore starts the first page ~340 ms later than a command-line address**
   (`firstNavigationStarted` 1249 ms warm vs 907 ms on first run; ARM64 943 vs ~750 ms).
   **tabs**: restoring after the hooks and the first layout is right, but the selected tab's
   page could be requested as soon as the model exists, with the rest restored lazily (asleep)
   as they are now.
6. **Mosaic.exe holds 261–283 MB private working set** with one page, in both engines, before
   any engine memory (v0.1 WPF: 252–294 MB, so inherited, not new). Only 60 MB of it is the
   managed heap. The most likely large native user (inferred, not yet measured in isolation) is
   the Chromium content blocker's V8 isolate (ClearScript, uBlock Origin's engine with every
   list compiled), which `BrowserModel`'s constructor builds at every start even when the first
   tab is a Gecko tab. **privacy** (`Blocker/BlockerEngine`): load it on the first
   Chromium tab, share a serialized engine with Gecko's, or cap the V8 heap; then re-measure
   (`memory.*.oneTab.mosaic.privateWorkingSetMB`).
7. **First-run file copies on the UI thread**: `ContentBlocker.Start` → `FilterListStore.Seed`
   copies every bundled filter list into the data folder synchronously inside the
   `BrowserModel` constructor, before the window exists. **privacy**: move it to the build task
   that already runs on the thread pool.
8. **Sleeping tabs work and are worth it**: unloading 9 background tabs gives back 76–86 MB in
   Gecko and 193–217 MB in Chromium (Chromium's per-tab cost, 19–25 MB, is ~2× Gecko's).
9. **Cold start costs 1.2–1.5 s more than warm** (window shown 1978 vs 815 ms x64, 2218 vs
   665 ms ARM64): reading Mosaic's and the Windows App SDK's files from disk. ReadyToRun files
   are larger but still cut cold first frame by 18–25 %.

## Call sites (winui)

The perf area marks what it can from its own files; these need one line each in the winui
area's files (`using Mosaic.Core.Performance;`):

| Where | Line |
| --- | --- |
| `Program.Main`, first line | `StartupTrace.Mark(StartupTrace.Main);` |
| `App.OnLaunched`, first line | `StartupTrace.Mark(StartupTrace.AppLaunched);` |
| `App.OnLaunched`, after `new MainWindow(…)` | `StartupTrace.Mark(StartupTrace.WindowCreated);` |
| `App.OnLaunched`, the start-up hook loop | `using (StartupTrace.Span("hook." + area)) start(model, shown);` |
| `Chromium/WebView2Engine`, when the shared environment is created | `StartupTrace.Mark(StartupTrace.ChromiumReady);` |
| `Automation/AutomationPipe.Start`, once listening | `StartupTrace.Mark(StartupTrace.AutomationReady);` |

With the hook spans, `results.json` gets `startup.<scenario>.span.hook.<area>` for every area,
and finding 4 can be split per area.

