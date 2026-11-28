# Mosaic for Windows: performance

"x64 and ARM64; low memory; fast startup; measured, not assumed" (`docs/windows-later.md`).
This page says how Mosaic is measured, what was measured, and what fails the build.

## The numbers

**The integrated app with the composed shell**: `win-next` 143bb5a (winui, shell, system, tabs
with session restore, library, downloads, passwords, productivity, platform, canvas) plus perf,
published with ReadyToRun. Run
[46157180240](https://github.com/SkillzNoLogic/Mosaic-browser/actions/runs/46157180240),
2026-11-29. Medians, p90 in brackets; milliseconds and MB; 3 first runs, 5 cold, 7 warm launches
per scenario, 3 memory sessions per engine.

For comparison, two earlier runs of the same harness, when the app still fell back to winui's
lighter `BasicShell` (the composed shell threw on Windows until 143bb5a): *BasicShell, ReadyToRun*
is run 46154381722 (win-next 1de0d50, same settings), *BasicShell, JIT* is run 46151810004 (the
same app before ReadyToRun). ARM64 ran on the same CPU every time, so its columns compare
directly; the x64 runner's CPU differed between runs (noted in the header).

| | x64 | BasicShell R2R | BasicShell JIT | ARM64 | BasicShell R2R | BasicShell JIT |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Runner CPU (4 logical processors, 16 GB) | Xeon 8573C | EPYC 7763 | EPYC 7763 | Cobalt 100 | Cobalt 100 | Cobalt 100 |
| **Warm start**: window shown | 601 (666) | 456 | 815 | 627 (671) | 416 | 665 |
| warm: runtime start → `main` | 76 | 73 | 95 | 77 | 66 | 82 |
| warm: start-up hooks begin (`modelReady`) | 630 | 514 | 909 | 652 | 450 | 715 |
| warm: **first frame** | 988 (1352) | 812 | 1406 | 1194 (1502) | 659 | 1066 |
| warm: Gecko running (`geckoReady`) | 2006 | 1894 | 2472 | 2254 | 1818 | 2125 |
| warm: **first page, Gecko** (session restore) | 5755 (6069) | 5578 | 6223 | 4745 (5481) | 4067 | 4402 |
| warm Chromium: first frame | 892 | 831 | 1435 | 1005 | 762 | |
| warm Chromium: **first page** | 1420 (2447) | 2266 | 1925 | 2665 (2841) | 2217 | 2534 |
| **Cold start** (file cache emptied): window shown | 1567 (1626) | 1681 | 1978 | 2559 (3592) | 1747 | 2218 |
| cold: first frame | 2307 | 2318 | 2824 | 3749 | 2503 | 3129 |
| cold: first page, Gecko | 8362 | 7914 | 7984 | 8922 | 6049 | 7370 |
| **First run** (empty data folder): window shown | 680 (1251) | 459 | 771 | 648 (1564) | 501 | 753 |
| first run: first frame | 1404 | 837 | 1465 | 1239 | 766 | |
| first run: first page, Gecko (address on the command line) | 6293 | 5856 | 6132 | 6135 | 5141 | 5684 |
| quit → exit, Gecko / Chromium | 1611 / 1001 | 1506 / 1132 | 1731 / 1271 | 512 / 1373 | 603 / 1334 | 504 / 1338 |
| launches that crashed while quitting (0xC000027B) | 22 of 28 | 21 of 26 | | 10 of 28 | 9 of 26 | |
| **Memory, 1 Gecko page** (private working set, all processes) | 689 | 645 | 640 | 591 | 750 | 621 |
| … Mosaic.exe / Firefox | 330 / 358 | 290 / 354 | 282 / 356 | 240 / 362 | 305 / 444 | 261 / 358 |
| commit, 1 Gecko page | 872 | 825 | 815 | 807 | 962 | 833 |
| **Memory, 1 Chromium page** | 369 | 348 | 344 | 329 | 345 | 340 |
| … Mosaic.exe / WebView2 | 298 / 69 | 277 / 71 | 275 / 69 | 264 / 64 | 280 / 66 | 274 / 66 |
| **10 Gecko tabs** / per extra tab | 809 / 14.4 | 779 / 14.9 | 757 / 13.0 | 679 / 9.7 | 855 / 11.6 | 694 / 8.2 |
| **10 Chromium tabs** / per extra tab | 590 / 24.6 | 570 / 24.7 | 570 / 25.0 | 490 / 18.0 | 538 / 21.4 | 508 / 18.7 |
| **Sleeping tabs** (9 background tabs unloaded): Gecko | 738 (−76) | 701 (−78) | 681 (−76) | 574 (−81) | 722 (−133) | 608 (−86) |
| Sleeping tabs: Chromium | 406 (−184) | 377 (−193) | 377 (−193) | 285 (−203) | 328 (−210) | 292 (−217) |
| **Idle CPU, 1 Gecko page** (% of one core) | **34.1** | 36.2 | 34.8 | **59.6** | 40.7 | 51.2 |
| … of which Firefox / Mosaic.exe | 33.2 / 0.9 | 35.3 / 0.9 | 33.9 / 0.9 | 58.7 / 0.9 | 39.9 / 0.8 | 50.4 / 0.8 |
| Idle CPU, 1 Chromium page | 1.5 | 1.3 | 0.9 | 0.5 | 0.3 | 0.3 |
| App size (self-contained) | 340 MB, 546 files | 340 MB | 283 MB | 363 MB, 542 files | 363 MB | 293 MB |

The v0.1 WPF app (same engines, measured the same way in run 46137779687, x64 on an EPYC 9V74,
ARM64 on Cobalt 100), for reference: warm window shown 569 / 657 ms, quit 264 / 351 ms (Gecko)
and 87 / 107 ms (Chromium), 1 Gecko page 651 / 628 MB, 1 Chromium page 353 / 318 MB, idle CPU
with a Gecko page 24 / 60 % of one core, 226 / 235 MB on disk.

Two runs of the same build (46157180240 and 46178198299) show how much the runners move: on
ARM64 the cold window time was 2559 and 3609 ms, the cold first frame 3749 and 5705 ms, the warm
first frame 1194 and 1406 ms; on x64 (same CPU both times) the warm first frame was 988 and
889 ms. Warm medians are the steadiest numbers; cold ones on ARM64 the least.

Memory varies between runs by up to ~70 MB on ARM64 (one Firefox sample was 519 MB instead of
~360 MB in run 46154381722; Mosaic.exe 240–305 MB depending on when the GC last ran), so single
memory differences below that are noise; the budgets allow for it. The x64 runners' CPUs differ
from run to run (EPYC 7763, EPYC 9V74, Xeon 8573C seen): the same build's warm window time was
815 ms on one and 615 ms on another.

## How it is measured

Everything runs on GitHub's hosted runners, on every push to `win-next` and `win2/perf` and on
request (`.github/workflows/windows-perf.yml`):

| | x64 | ARM64 |
| --- | --- | --- |
| Runner | `windows-latest` (Windows Server 2025, 4 vCPU, 16 GB) | `windows-11-arm` (Windows 11, Cobalt 100, 4 vCPU, 16 GB) |
| Build | `scripts/build.ps1 -Runtime win-x64` | `scripts/build.ps1 -Runtime win-arm64` |
| Gecko | Firefox ESR x64 from `bootstrap.ps1` | Firefox ESR ARM64 from `bootstrap.ps1` |

Both builds are native, published with ReadyToRun as releases are (no emulation; the harness notes it if the app's PE machine differs from
the machine's). The harness is `windows/scripts/perf/run-perf.ps1` (Windows PowerShell 5.1, no
dependencies); run it on any PC after `build.ps1` and `bootstrap.ps1`:

```powershell
.\windows\scripts\perf\run-perf.ps1                      # everything, ~25 min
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

Three launches per engine: load one test page, wait 10 s, measure; measure CPU for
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

**How the numbers are chosen.** From two CI runs of the same build (`measuredIn`: 46157180240
and 46178198299, the composed shell, ReadyToRun), taking the higher of the two: time budgets
are that median (or p90) + 30 % (rounded up to 50 ms), at least + 150 ms, because hosted runners vary by 10–30 % between runs (different x64 CPUs);
memory budgets + 20 % over the highest of the run's samples and the two previous runs' medians,
rounded up to 10 MB (memory moves by up to ~70 MB between runs); idle CPU with Chromium an absolute 3 % of
one core; idle CPU with Gecko the highest sample + 30 % for now (a known regression, below:
lower it to 5 once fixed). Required budgets (a run that does not produce them fails): warm
window shown, warm first frame, memory with one page in each engine.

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

Measured by the `publish-settings` job (run 46151810004, win-next 1de0d50, which still ran
`BasicShell`; each variant published self-contained and launched 2× first run, 3× cold, 7× warm
on one runner; change against `jit`). With the composed shell there is more start-up code for
ReadyToRun to precompile, so its share should only grow; re-run the job to see.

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
  ~400 ms sooner on x64 and ~320 ms on ARM64, for +56/+69 MB on disk. Confirmed on the same x64
  CPU by the next main run (46154381722 vs 46151810004): warm first frame 1406 → 812 ms, window
  shown 815 → 456 ms, cold first frame 2824 → 2318 ms; ARM64 1066 → 659 ms. Without it the JIT
  compiles ~10,700 methods (4 s of CPU) in a session; with it ~5,200 remain (generic
  instantiations over WinRT types, lambdas and tier-1 recompiles).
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

From the composed-shell run (46157180240) unless stated; x64 / ARM64 medians. ARM64 compares
cleanly with the earlier runs (same CPU). Reported to the integrator for the owning areas.

1. **shell — the composed shell adds ~535 ms to the warm first frame on ARM64** (659 → 1194 ms
   against BasicShell, both ReadyToRun; x64 812 → 988 ms on a different CPU) **and ~1.25 s to
   the cold first frame** (2503 → 3749 ms). About 200 ms of it is before the window is shown
   (window shown 416 → 627 ms, `modelReady` 450 → 652 ms: building the shell's visual tree in
   `MainWindow`); the other ~330 ms is between the start-up hooks and the first frame (652 →
   1194 ms vs 450 → 659 ms). First run: first frame 766 → 1239 ms. Mosaic.exe also holds
   ~40 MB more on x64 with the shell (290 → 330 MB with a Gecko page, 277 → 298 MB with
   Chromium; within run-to-run noise on ARM64). Build the parts of the shell that are not
   visible at start (settings, sidebars, menus, panels) on first use, and let the toolbar and
   tab strip come first.
2. **winui (Gecko engine) — idle CPU with a Gecko page: 34 % / 60 % of one core** while nothing
   happens (Chromium: 1.5 % / 0.5 %; v0.1 WPF: 24 % / 60 %). It is all the main `firefox.exe`
   (33 % / 59 %; Mosaic.exe 0.9 %): `GeckoEngine.PollInterval` is 200 ms, so the agent's
   `state()` is evaluated over the remote debugging protocol five times a second forever. It
   breaks "no timers faster than once a second while nothing is happening" and costs battery.
   Poll fast only while a tab loads or just after input and back off to ≥ 1 s when idle, or let
   the agent push events (shared agent: additive, guarded change).
3. **privacy + winui — the first Gecko page waits ~3.7 s after Gecko is running** (warm:
   `geckoReady` 2006 ms, page loaded 5755 ms; ARM64 2254 → 4745 ms) for a 60 KB local page that
   Chromium shows in 0.7 s. `GeckoEngine.StartAsync` includes `OnStarted`, which the model sets
   to `Blocker.ConfigureGeckoAsync()` (uBlock Origin's engine compiling every filter list inside
   Gecko) followed by loading all extensions, and the first page waits for both. Load a
   serialized engine (uBO's "selfie") instead of recompiling the lists at each start, or start
   the page and hold only its network requests until the filter is ready; load extensions after
   the first page.
4. **winui — most quits crash, and quitting takes 1–1.6 s.** 22 of 28 launches on x64 and 10 of
   28 on ARM64 ended with 0xC000027B (stowed exception, in Microsoft.UI.Xaml.dll or
   CoreMessagingXP.dll, Application log) while quitting; first runs and Gecko memory sessions
   are the ones that exit cleanly. quit → exit: 1611 / 1001 ms (Gecko / Chromium) on x64,
   512 / 1373 ms on ARM64 (v0.1 WPF: 264 / 87 ms). Look at the shut-down order of the window,
   the dispatcher and the engines; also **platform**, whose `Closed` handler blocks the UI
   thread for up to 1 s (`platform.Store.FlushAsync().Wait(TimeSpan.FromSeconds(1))`), and
   **downloads/tabs**, whose `Closed` handlers flush synchronously. The harness records every
   launch's exit code (`results.json` → `exits`, and a note).
5. **tabs — session restore starts the first page later than a command-line address**: warm
   `firstNavigationStarted` 767 ms vs `modelReady` 630 ms (x64), and on the BasicShell runs
   1249 ms (restore) vs 907 ms (command line). Request the selected tab's page as soon as the
   model exists; restore the rest asleep, as now.
6. **privacy — Mosaic.exe holds 240–330 MB private working set** with one page, before any
   engine memory (v0.1 WPF 252–294 MB, so mostly inherited). Only a fraction is managed heap.
   The most likely large native user (inferred, not yet measured in isolation) is the Chromium
   content blocker's V8 isolate (ClearScript, uBlock Origin's engine with every list compiled),
   which `BrowserModel`'s constructor builds at every start even when the first tab is a Gecko
   tab. Build it on the first Chromium tab, or share a serialized engine with Gecko's; then
   compare `memory.*.oneTab.mosaic.privateWorkingSetMB`.
7. **privacy — first-run file copies on the UI thread**: `ContentBlocker.Start` →
   `FilterListStore.Seed` copies every bundled filter list into the data folder synchronously in
   the `BrowserModel` constructor, before the window exists. Move it into the build task that
   already runs on the thread pool.
8. **Sleeping tabs work**: unloading 9 background tabs gives back 76–81 MB in Gecko and
   184–203 MB in Chromium (a Chromium tab costs 18–25 MB, a Gecko tab 10–14 MB).
9. **Cold start** costs ~1.3 s (x64) / ~2.5 s (ARM64) more than warm to the first frame: reading
   Mosaic's and the Windows App SDK's files from disk. ReadyToRun files are larger but still cut
   the cold first frame by 18–25 % (BasicShell measurements).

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

