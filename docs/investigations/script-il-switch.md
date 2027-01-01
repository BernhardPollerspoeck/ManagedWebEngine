# Script.IL as the default engine: the evidence before the switch (#1498)

#1498 switches the headless host, the renderer and the demos from Jint to the own JavaScript engine Script.IL, Jint staying
selectable. Before the switch the ticket asks for numbers of both engines: test262, every WPT testharness.js directory, the
real sites and bot checks, the acceptance check of real sites, Speedometer and the soak run. This file keeps them, with
where and how they were measured; the pull request quotes it.

## Where it ran

- **Machine:** the agent container: 2 CPUs, network on, Playwright's Chromium installed. The runners as Release builds,
  each run started by hand with the runner's own `--engine jint|il` (CLAUDE.md, #1583).
- **Engine:** `main` at `7fef12d90` (31.12.2026, the measurements of 10:24 UTC) and `142a06513` (01.01.2027, the WPT
  chunks below).
- The nightly run with `--both-engines` does not finish within GitHub's 6 hours per job, and the workflow GitHub runs is still
  the old one without it; `ci/github-actions/engines.yml` runs the same checks in parallel jobs. The numbers here come from
  the agent container instead, as decided in the ticket on 01.01.2027.

## Measured on 31.12.2026 (`7fef12d90`)

| Check | Jint | Script.IL | Criterion |
|---|---|---|---|
| test262 (`language`, `built-ins`), the checked-in lists of passed tests | 46251 of 46342 | 45583 of Jint's 46342 (**98.4 %**) | at least 96.7 % on the same tests: met |
| test262, skipped features | contract and Jint's own gaps | only what the script contract cannot express (cross-realm, IsHTMLDDA, host-gc-required, text and bytes modules) | met |
| WPT testharness.js `dom/events` (200 pages, both under load) | 286 of 792 subtests | 347 of 762 subtests | directory not worse: met (3 pages fewer, all timeouts of the click dispatch; 21 pages more) |
| Real sites (`tests/real-sites.txt`) | 14 of 14 loaded | 13 of 14 loaded | github timed out on Script.IL under load; repeated, both engines timed out there: not worse |
| Bot checks (`tests/bot-checks.txt`, with the Firefox mask) | 7 of 7 loaded | 7 of 7 loaded, screenshots ~100 % alike | not worse; **more console errors** on Script.IL: google-signin without the mask 318 instead of 0, microsoft-signin 2 / 3 instead of 0 / 0, github-signin 6 / 6 instead of 3 / 3 |
| Speedometer 3, the step parts both engines finished (TodoMVC-JavaScript-ES5, TodoMVC-React-Redux, TodoMVC-Vue, TodoMVC-jQuery, `--steps`) | 3255.0 ms | 2073.9 ms (**0.64** of Jint's) | better: met; no workload finishes in either engine, so there is no score |
| Soak run, 4 min per engine (`--tabs 4 --interval-seconds 10`) | passed, 0 crashes | passed, 0 crashes | too short to rate a process; the 45 min runs are below |

Speedometer per step:

| Workload | Step | Jint ms | Script.IL ms |
|---|---|---:|---:|
| TodoMVC-JavaScript-ES5 | Adding100Items-sync | 293.4 | 189.2 |
| TodoMVC-JavaScript-ES5 | Adding100Items-async | 24.2 | 45.7 |
| TodoMVC-React-Redux | Adding100Items-sync | 2733.6 | 1558.0 |
| TodoMVC-React-Redux | Adding100Items-async | 203.9 | 281.0 |

Only Script.IL finished the CompletingAllItems and DeletingAllItems parts of TodoMVC-React-Redux; only Jint finished
Adding100Items of TodoMVC-Vue.

## Still open

Every WPT testharness.js directory (about 105 minutes per engine), the acceptance check of real sites
(`tests/acceptance-sites.txt`, 64 sites) and the 45 minute soak run, each on both engines. A session of the agent has at
most two hours and stops every process it started, so the WPT pages run in chunks of directories, each chunk on Jint and
then on Script.IL right after, so every finished chunk compares both engines under the same load:

| Chunk | Directories |
|---|---|
| c1 | webaudio, shadow-dom, webrtc, IndexedDB, custom-elements |
| c2 | intersection-observer, web-animations, selection, WebCryptoAPI, wasm, webcodecs, streams, fullscreen, FileAPI, mediacapture-streams |
| c3 | the smaller rest (encoding, resize-observer, editing, inert, encrypted-media, compression, media-source, …) |
| c4 | dom |
| c5 | html |
| c6 | css |

The results of each chunk follow here as they finish.
