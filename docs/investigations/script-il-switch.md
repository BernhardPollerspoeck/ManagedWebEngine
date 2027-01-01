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

### c1 (01.01.2027, `142a06513`)

Jint: WPT testharness: 11679 of 16948 subtests passed, 1224 pages, 156 timed out, 21 harness errors, 0 not reached within the budget, 858 s

Script.IL: WPT testharness (own engine): 9406 of 13925 subtests passed, 1224 pages, 65 timed out, 63 harness errors, 0 not reached within the budget, 1102 s

| Directory | Pages | Jint passed | Script.IL passed | Script.IL − Jint |
|---|---:|---:|---:|---:|
| IndexedDB | 229 | 318 of 1373 | 990 of 1374 | 672 |
| custom-elements | 46 | 464 of 1008 | 485 of 983 | 21 |
| custom-elements/form-associated | 22 | 55 of 129 | 47 of 129 | -8 **worse** |
| custom-elements/htmlconstructor | 2 | 0 of 20 | 4 of 20 | 4 |
| custom-elements/parser | 17 | 8 of 31 | 8 of 32 | 0 |
| custom-elements/reactions | 56 | 194 of 489 | 189 of 489 | -5 **worse** |
| custom-elements/registries | 37 | 2177 of 2729 | 2160 of 2662 | -17 **worse** |
| custom-elements/state | 5 | 8 of 28 | 8 of 28 | 0 |
| custom-elements/upgrading | 7 | 4 of 30 | 16 of 30 | 12 |
| shadow-dom | 67 | 497 of 743 | 500 of 743 | 3 |
| shadow-dom/declarative | 20 | 3724 of 3760 | 786 of 831 | -2938 **worse** |
| shadow-dom/focus | 38 | 11 of 87 | 11 of 80 | 0 |
| shadow-dom/focus-navigation | 55 | 0 of 105 | 0 of 106 | 0 |
| shadow-dom/leaktests | 4 | 0 of 4 | 0 of 4 | 0 |
| shadow-dom/untriaged | 54 | 225 of 251 | 215 of 251 | -10 **worse** |
| webaudio | 1 | 7 of 7 | 7 of 7 | 0 |
| webaudio/the-audio-api | 296 | 3978 of 4324 | 3971 of 4326 | -7 **worse** |
| webrtc | 197 | 9 of 1599 | 9 of 1599 | 0 |
| webrtc/legacy | 5 | 0 of 29 | 0 of 29 | 0 |
| webrtc/protocol | 52 | 0 of 154 | 0 of 154 | 0 |
| webrtc/simulcast | 14 | 0 of 48 | 0 of 48 | 0 |
| **Total** | 1224 | 11679 of 16948 | 9406 of 13925 | -2273 **worse** |

Script.IL is worse in 7 directories, so the criterion "in no directory worse than Jint" is not met. The pages behind it
(subtests Jint passes more):

| Page | Jint | Script.IL | What Script.IL lacks |
|---|---|---|---|
| shadow-dom/declarative/gethtml.html | 2930 of 2930 | timeout (no result within 10 s) | too slow for the runner's 10 s: the page's 2930 `getHTML` subtests |
| custom-elements/registries/define.html | 17 of 70 | error | `customElements` of another window (an iframe's) is undefined |
| custom-elements/pseudo-class-defined(-customized-builtins).html | 22 of 24, 14 of 16 | error after 12, 4 | `defaultView` of a document without a browsing context |
| shadow-dom/declarative/declarative-shadow-dom-basic.html | 21 of 22 | 13 of 22 | feature detection and reflection of `shadowRootMode` (`HTMLTemplateElement`) |
| custom-elements/reactions/*, ElementContentEditable, customized-builtins/HTMLLabelElement | | | attributeChanged reactions of reflected attributes (`translate`, `contentEditable`, `htmlFor`) |
| custom-elements/builtin-coverage.html, parser-custom-element-in-foreign-content.html | | | `Illegal constructor` for some built-in elements; `SVGElement` is not defined |
| custom-elements/form-associated/* | | | `ElementInternals.setFormValue(null)`: Illegal invocation; form association by the parser |
| shadow-dom/untriaged/* | | | `Selection.addRange` rejects a Range; `label.for`; a shadow tree's document accessors; `assert_equals is not defined` in the pages' frames |
| webaudio/the-audio-api (3 pages) | | timeouts | too slow for the 10 s |
