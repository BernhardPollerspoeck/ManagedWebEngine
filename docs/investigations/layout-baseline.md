# Layout baseline: layouts, long tasks and DOM changes (#1477)

The "before" of the incremental style and layout (epic "Inkrementelles Layout, lange Tasks abbauen", item 7 of the CEO): how
much time style and layout cost today on the real sites and after typical DOM changes. Today every change lays out the whole
document again (`RenderingPipeline.LayOut`, with up to 4 more passes for container queries). No change to the layout in this
ticket; the numbers are meant to be measured again with the same commands after each step of the epic.

## What was measured

- **Engine under test:** `main` at commit `10ea1e9e3` (2026-12-22, "PR 45 Review 2026-12-22 06:40: 8 tickets"). The
  measuring tools were added on top of it on the ticket branch (`b2463019d` for the real-site option, `2589e0295` for the
  benchmarks); they change no engine code.
- **Machine:** the agent container, 2 cores of an AMD EPYC-Milan, 15 GB RAM, Linux, .NET 11, Release build. Numbers depend on
  the machine and the network: compare runs on the same machine only.
- **Real sites:** `tests/real-sites.txt` (14 sites) three times, each run
  `dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- tests/real-sites.txt <folder> --layout-metrics`
  (defaults: 30 s to the load event, 2 s settle). Each run took 5.5 to 6.6 min.
- **Google:** the `google-signin` line of `tests/bot-checks.txt` (https://accounts.google.com/ServiceLogin) three times, as the
  bot-check investigation runs it: a list with that one line and
  `--firefox-mask --settle-seconds 8 --layout-metrics`. The own identity gets Google's lite flow (`WebLiteSignIn`), the
  Firefox mask the full sign-in app (`GlifWebSignIn`), where the long style and layout tasks of the bot-check report came from.
- **Figures per site** (the engine's `GetPerformanceMetrics`, read by the real-site worker after the settle time, before the
  screenshots; over the page's whole lifetime, layouts forced by scripts included):
  layouts and layout ms (`PerformanceCounters.Layouts/LayoutMs`), style recalcs and style ms, and among the page's long tasks
  (over 50 ms; the engine keeps the latest 50) those of kind `StyleLayout` (the tasks that spent most of their time in style and
  layout): their number, their total duration and the longest. A task's duration is the whole task, so "their ms" can be
  larger than layout ms plus style ms of the counters.
- **Spread:** every cell is the median of the three runs with the smallest and the largest value in brackets. Status per run:
  L loaded, T timed out (no load event within 30 s).

## Real sites (`tests/real-sites.txt`)

| Site | Status (3 runs) | Load s | Layouts | Layout ms | Style recalcs | Style ms | StyleLayout tasks | their ms | longest ms |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|
| wikipedia | L/L/L | 25.1 (24.3–25.3) | 5 (5–5) | 15386 (14837–15666) | 6 (6–6) | 7288 (6817–7471) | 5 (5–5) | 28151 (27093–28603) | 16361 (15474–16424) |
| github | T/T/T | - | - | - | - | - | - | - | - |
| microsoft-learn | L/L/L | 14.8 (12.3–19.6) | 4 (4–4) | 3376 (2716–4436) | 5 (5–5) | 1447 (1156–2013) | 4 (3–4) | 6666 (3400–7115) | 4604 (1659–4606) |
| heise | T/L/L | 15.9 (15.6–16.3) | 8 (8–8) | 6929 (6788–7071) | 10 (10–10) | 6215 (5933–6496) | 7 (7–7) | 15157 (14998–15316) | 8274 (8234–8313) |
| orf | L/L/L | 13.6 (13.4–19.7) | 14 (13–14) | 3275 (3071–6760) | 16 (15–16) | 5515 (5358–5558) | 6 (5–6) | 6676 (6492–9983) | 2148 (1819–4493) |
| wordpress-news | L/L/L | 14.5 (12.8–18.4) | 22 (22–22) | 6103 (3903–6819) | 23 (23–23) | 3462 (2871–3727) | 6 (6–6) | 6246 (6201–8763) | 4581 (4561–6690) |
| hacker-news | L/L/L | 3.8 (3.6–4.0) | 3 (2–3) | 615 (568–668) | 4 (3–4) | 231 (206–284) | 2 (1–2) | 291 (269–316) | 172 (162–269) |
| reddit | L/L/L | 1.4 (1.3–1.6) | 2 (2–2) | 264 (252–292) | 3 (3–3) | 144 (141–168) | 1 (1–1) | 722 (705–812) | 722 (705–812) |
| timelane | L/L/L | 8.4 (8.0–8.7) | 3 (3–3) | 4212 (4035–4546) | 4 (4–4) | 859 (845–875) | 2 (2–2) | 6630 (6198–6910) | 4382 (4238–4595) |
| proxypass | L/L/L | 5.9 (5.9–5.9) | 8 (8–8) | 1505 (1495–1509) | 9 (9–9) | 1008 (991–1060) | 2 (2–2) | 751 (738–765) | 398 (370–401) |
| nodus | L/L/L | 7.0 (6.5–7.2) | 55 (52–56) | 3123 (2802–3239) | 64 (61–65) | 456 (443–516) | 29 (28–30) | 3292 (2980–3360) | 216 (196–229) |
| qsp | L/L/L | 4.1 (4.1–4.3) | 3 (3–3) | 1125 (904–1167) | 4 (4–4) | 581 (572–583) | 2 (1–2) | 1038 (394–1038) | 527 (394–530) |
| vandle | L/L/L | 6.5 (6.2–6.5) | 4 (4–4) | 2414 (1938–2636) | 5 (5–5) | 461 (450–541) | 3 (3–3) | 2218 (1652–2404) | 814 (667–942) |
| anvil | L/L/L | 4.6 (4.6–5.0) | 5 (5–6) | 1615 (1591–1732) | 6 (6–7) | 339 (324–344) | 0 (0–0) | 0 (0–0) | 0 (0–0) |

- **github** timed out in all three runs and gave no figures: the engine did not answer the request for its figures within
  10 s (the worker's evidence limit) and painted no frame in 30 s, so its engine thread was busy the whole time; **heise** did
  the same in run 1 (its cells are the median of runs 2 and 3). Both are candidates for the longest tasks of this list, but
  the tool cannot read the counters of a thread that never comes back.
- The longest style and layout tasks of the list: wikipedia 16.4 s (5 tasks, 28 s in total, 15.4 s layout for only 5
  layouts: about 3 s per full layout), heise 8.3 s, wordpress-news 4.6 s, microsoft-learn 4.6 s, timelane 4.4 s.
- nodus lays out 55 times (many small updates while it loads), each cheap (about 57 ms), 29 StyleLayout tasks of at most 0.2 s.
- Run 1 overlapped for its first six sites (to wordpress-news) with a build and a trial run of the benchmarks on the same 2
  cores: its values are the maxima of microsoft-learn, orf and wordpress-news; runs 2 and 3 and the Google runs ran alone.
- Chromium 156 (Playwright's) loaded all 14 sites in every run; its long tasks are in each run's `summary.md`, not here: the
  tool reads no layout counter from it.

## Google sign-in (`tests/bot-checks.txt`, `google-signin`)

Own identity (lite flow `WebLiteSignIn`):

| Site | Status (3 runs) | Load s | Layouts | Layout ms | Style recalcs | Style ms | StyleLayout tasks | their ms | longest ms |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|
| google-signin | L/L/L | 6.6 (6.0–7.7) | 4 (4–4) | 396 (376–400) | 8 (8–8) | 274 (266–372) | 2 (1–2) | 123 (56–159) | 71 (56–105) |

Firefox mask (the full sign-in app `GlifWebSignIn`):

| Site | Status (3 runs) | Load s | Layouts | Layout ms | Style recalcs | Style ms | StyleLayout tasks | their ms | longest ms |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|
| google-signin | T/T/T | - | 15 (15–15) | 26422 (23920–26507) | 16 (16–16) | 2140 (2098–2178) | 8 (8–8) | 21916 (20587–22926) | 8023 (7805–8565) |

With the Firefox mask Google's sign-in app never fires the load event within 30 s (in all three runs; the bot-check report saw
it load after 17 to 21 s with the longer timeout of that run), but the engine answered: 15 layouts cost 26.4 s, 8 tasks went
mostly to style and layout with 21.9 s in total, the longest 8.0 s (7.8 to 8.6 s). That is the 6 to 9 s task of the
bot-check report (6.1 s on 2026-12-17, 8.3 s on 2026-12-21), reproduced: about 1.8 s per full layout of that document.

## Micro-benchmarks: one DOM change, then style and layout

`DomChangeBenchmarks` (`tests/ManagedWebEngine.Benchmarks/PipelineBenchmarks.cs`), three runs of
`tests/run-benchmarks.sh artifacts/benchmarks --filter '*DomChange*'` (BenchmarkDotNet short job: 1 launch, 3 warm-up and
3 measured iterations of about 100 ms, in process). The page is generated in code: a text field, a list of 2000 items
(padding, a border) and 200 paragraphs, 1024 × 768. Each operation makes one change and runs the pipeline's style and layout
update (`RenderingPipeline.LayOut`, container queries included), as the engine does before the next frame:

- `Typing`: one character more in the text field (`FormControlState.SetValue`; back to empty every 32 characters);
- `ListInsert`: one item inserted before the middle item of the list, the next operation removes it again;
- `ClassToggle`: the class `active` (colour and weight) switched on and off on the middle list item.

| Change | Mean per change, median of 3 runs (min–max) | Run 1 | Run 2 | Run 3 | Allocated per change |
|---|---:|---:|---:|---:|---:|
| Typing | 187.0 ms (179.2–238.2) | 238.2 ms | 179.2 ms | 187.0 ms | 232 MB |
| ListInsert | 204.1 ms (198.2–204.4) | 204.1 ms | 198.2 ms | 204.4 ms | 291 MB |
| ClassToggle | 209.3 ms (197.5–210.3) | 210.3 ms | 209.3 ms | 197.5 ms | 259 MB |

One typed character costs as much as a list insert or a class change: about 0.2 s and a quarter of a gigabyte of allocations,
because each of them restyles and lays out the whole document of about 4,600 elements. An incremental layout should bring
`Typing` and `ClassToggle` down to the cost of the changed boxes and their line, `ListInsert` to the list's block.

## After the layout cache (#1479)

Measured on 2026-12-23 in the agent container: `main` at `237b28826` (with the incremental box tree of #1478) against the
ticket branch of #1479 on top of it. One run each, not three: read the numbers as a direction, not as a median.

### Micro-benchmarks

`tests/run-benchmarks.sh <folder> --filter '*DomChange*'`, nothing else running.

| Change | main: mean | main: allocated | #1479: mean | #1479: allocated |
|---|---:|---:|---:|---:|
| Typing | 178.5 ms | 227 MB | 3.3 ms | 0.18 MB |
| ListInsert | 188.5 ms | 287 MB | 141.3 ms | 166 MB |
| ClassToggle | 220.5 ms | 254 MB | 151.1 ms | 29 MB |

Three parts of #1479 make these: the layout cache (a box the box tree builder kept, laid out again under the same constraints,
gets its last result); the box tree keeping subtrees that use counters or quotes where they begin with the same counter state
(before, every list item was a volatile use, so the list and its 2000 items were built and laid out again on every change);
and layout roots (a box built again around a changed child takes its predecessor's fragments where the child, a clipping box,
keeps its size). Typing lays out only the text field and its line, a factor of about 50. ClassToggle and ListInsert gain a
third and allocate far less (ClassToggle a ninth); what is left is mostly not layout: the style update of the changed element
and its siblings, and for ListInsert the 1000 items after the insert, which are built and laid out again because their
markers count one more (the list is not a layout root: its height follows its items).

### Real sites (`tests/real-sites.txt`)

`dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- tests/real-sites.txt <folder> --layout-metrics`, main
then the branch. The run of main overlapped with builds on the same 2 cores, the branch's only partly: its times are a bit
too high, the branch's a bit too low. Before → after:

| Site | Layouts | Layout ms | Style ms | StyleLayout tasks | their ms | longest ms |
|---|---:|---:|---:|---:|---:|---:|
| wikipedia | 5 → 5 | 15352 → 4900 | 7591 → 7944 | 5 → 5 | 28607 → 18430 | 16291 → 12015 |
| github | - → 7 | - → 1631 | - → 7709 | - → 5 | - → 12068 | - → 8353 |
| microsoft-learn | 4 → 4 | 4724 → 560 | 1704 → 1150 | 4 → 1 | 9558 → 191 | 5449 → 191 |
| heise | 5 → 10 | 8183 → 2963 | 9544 → 6109 | 4 → 9 | 20954 → 11390 | 14043 → 6766 |
| orf | 14 → 14 | 3096 → 1009 | 5647 → 4907 | 6 → 5 | 6796 → 4313 | 1674 → 1212 |
| wordpress-news | 17 → 22 | 12227 → 1046 | 5875 → 3961 | 6 → 5 | 12069 → 6025 | 7516 → 4416 |
| hacker-news | 2 → 2 | 533 → 402 | 334 → 236 | 1 → 0 | 180 → 0 | 180 → 0 |
| reddit | 2 → 2 | 279 → 207 | 144 → 144 | 1 → 1 | 760 → 697 | 760 → 697 |
| timelane | 3 → 3 | 6736 → 919 | 1565 → 902 | 2 → 1 | 13388 → 841 | 12022 → 841 |
| proxypass | 8 → 8 | 1836 → 635 | 1267 → 1164 | 2 → 2 | 883 → 485 | 468 → 297 |
| nodus | 35 → 79 | 5437 → 904 | 1000 → 541 | 15 → 4 | 5102 → 373 | 643 → 111 |
| qsp | 3 → 3 | 995 → 710 | 907 → 607 | 1 → 0 | 519 → 0 | 519 → 0 |
| vandle | 4 → 4 | 4698 → 1332 | 1102 → 509 | 3 → 1 | 3384 → 824 | 1710 → 824 |
| anvil | 4 → 6 | 2430 → 494 | 518 → 329 | 0 → 0 | 0 → 0 | 0 → 0 |

The long style and layout tasks shrink on most sites: wikipedia's layout time from 15.4 to 4.9 s (longest task 16.3 → 12.0 s,
now mostly style), microsoft-learn's longest task from 5.4 to 0.2 s, timelane's from 12.0 to 0.8 s, heise's from 14.0 to
6.8 s. github loaded with the branch (it timed out on main); heise and nodus lay out more often in the same settle time,
since each layout is cheaper. Style time is not part of this ticket and stays as it was.

### The sample page (`IncrementalLayoutSample.html`)

The demo's sample page, measured per change with the headless host (Release, `--timings`): the difference between a page
that makes 12 changes of one kind while it loads and one that makes 2, divided by 10, so warm. Style | layout per change,
`main` at `237b28826` → the ticket branch (commit `aa96fe55b`):

| Change | main | #1479 |
|---|---:|---:|
| Typing | 2 \| 228 ms | 5 \| 22 ms |
| A line added to the box of a fixed size (layout root) | 49 \| 212 ms | 62 \| 17 ms |
| A switched class | about 30 \| 172 ms | about 80 \| 32 ms |

Of typing's 22 ms, the formatting contexts take about 6 ms (seven boxes: the panel, the field and its line, body, html);
the rest are the walks over the whole page after the layout (positioning the out-of-flow boxes, the document size), which
the ticket leaves for later. A line added to the box lays out the box and its new line only (the layout root holds); what is
left is the style update. The switched class restyles all 2000 items in both (the style engine counts 2001 restyled elements
per change with and without the layout cache), but its style phase takes about 50 ms more with the cache on; garbage
collection settings (server GC, a larger gen0 budget) do not change that. The cause is not found yet; in total a switched
class still falls from about 200 to about 115 ms.

### Baselines

Run by hand as the autotest steps run them. Acid2 passes (on `aa96fe55b` and after). The render comparison of the reference
pages (on `aa96fe55b`): 116 of 132 match their reference, `webgpu/cube` and `webgpu/triangle` differ only because the shell
had no WebGPU adapter (the page says so), 12 pages have no reference yet and the two animation pages are shot per time (no
reference under their own name), as on `main`.

All WPT reftests: 4654 of 11367 on `a302d499a` and 4655 and 4659 in two runs of `aa96fe55b`; no page of the baseline's
passed list fails alone. In those runs four pages each failed with "the render process ended": the runner's render process
was killed (exit code 137) by the container's memory limit of 2 GB.

The same full run with `--gate`, one after the other on the same machine, on `48b41568e` (the branch) and on `main` at
`237b28826`, the render process's memory sampled every 2 s:

| | WPT reftests passed | Gate | Render process killed | Timed out | Highest memory of the render process |
|---|---:|---|---:|---:|---:|
| `main` | 4653 | 4 regressions, 25 newly passed | 3 | 8 | 1.50 GB |
| #1479 | 4657 | 2 regressions, 27 newly passed | 4 | 0 | 1.51 GB |

The memory peak and the killed render processes are there on `main` as well, so they do not come from the layout cache:
the render process's .NET heap may take up to 75 % of the container's 2 GB, and with the runner next to it the container
runs out. Both regressions on the branch are pages whose render process was killed (they pass alone); so are three of the
four on `main`, the fourth timed out. An earlier comparison over css/CSS2 and css/css-flexbox alone had seemed to show a
higher peak on the branch (1.5 against 1.0 GB); there `main`'s render process was restarted ten times after timeouts, which
reset its memory. The gate of the nightly run is as exposed to these kills on `main` as on the branch.

## Before the performance epic (#1613)

The "before" numbers of the epic "Performance: Alltagsseiten ohne lange Tasks, Speedometer mit Wert", measured on 2027-01-01 in
the agent container (2 cores, Linux, .NET 11, Release) on `main` at `142a06513` with the counters of #1613 on top (the ticket
branch). The host was busy (load average around 17 on the 2 cores during the runs): one run each, read them as a direction.

### What the engine reports now

- **Per long task** (`LongTask`, over 50 ms): besides its kind, `ScriptMs`, `StyleMs` and `LayoutMs` apart, `RestyledElements`
  (the elements the style engine computed again in the task) and `FullStyleRecalcs` with their `FullStyleRecalcReasons`. The
  rest of a task is parse, paint, raster and other work. Script time includes the style and layout a script forces
  (`getComputedStyle`, `offsetHeight`), which then count in style and layout too: in a task of kind `Script` the parts can add up
  to more than the task.
- **Full style recalculations** and their reasons (`StyleRecalcReasons`): `Initial` (the document's first style), `StyleSheets`
  (a sheet inserted, removed or changed through CSSOM), `Viewport` (viewport, device pixel ratio or media type), `Insertion`
  (nodes inserted or removed directly under the document, its root element or the body: the body's whole subtree is styled
  again), `Attribute` (an attribute of the root element or the body that its subtree depends on, such as `class`), `Other`.
  The page reports them per reason over its lifetime (`PerformanceMetricsReported.FullStyleRecalcs`), with the restyled
  elements (`RestyledElements`).
- **The longest tasks** (`PerformanceMetricsReported.LongestTasks`): the 20 longest of the page's lifetime, beside the latest 50
  (`LongTasks`), in process and out of process (the renderer sends them over the IPC as the other figures).
- `--layout-metrics` of `tests/ManagedWebEngine.RealSites` shows them in `summary.md`: the table "Style and layout" got the
  columns "Restyled elements" and "Full style recalcs", and the new table "Longest tasks" lists each site's five longest tasks
  with their split.

### Real sites with Jint (`tests/real-sites.txt`)

`dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- tests/real-sites.txt <folder> --layout-metrics`; the run
took 6 min. Status: L loaded, T timed out. Style and layout ms over the page's lifetime; longest task: the
longest of the page's lifetime and its split.

| Site | Engine | Status | s | Style ms | Layout ms | Restyled elements | Full style recalcs | Long tasks | Longest task ms |
|---|---|---|---:|---:|---:|---:|---|---:|---|
| wikipedia | Jint | L | 28.9 | 11131 | 7689 | 82063 | Initial 1, Insertion 1, Attribute 1 | 12 | 17576 = script 60, style 5791, layout 3831 |
| github | Jint | T | - | - | - | - | - | - | - |
| microsoft-learn | Jint | L | 10.8 | 1354 | 616 | 1679 | Initial 1, Insertion 1, Attribute 1 | 8 | 4014 = script 64, style 984, layout 368 |
| heise | Jint | L | 13.6 | 7051 | 2889 | 18465 | Initial 2, StyleSheets 1, Insertion 1 | 13 | 8023 = script 105, style 4676, layout 990 |
| orf | Jint | L | 24.3 | 8747 | 2502 | 8255 | Initial 2, StyleSheets 2, Insertion 2, Attribute 1 | 22 | 5628 = script 38, style 816, layout 564 |
| wordpress-news | Jint | L | 12.6 | 4380 | 1241 | 4788 | Initial 1, Insertion 1, Attribute 1 | 15 | 5162 = script 1367, style 1903, layout 563 |
| hacker-news | Jint | L | 4.4 | 321 | 400 | 782 | Initial 1 | 6 | 2766 = script 25, style 319, layout 371 |
| reddit | Jint | L | 1.4 | 147 | 247 | 22 | Initial 1 | 3 | 1536 = script 24, style 0, layout 0 |
| timelane | Jint | L | 6.0 | 899 | 1032 | 1578 | Initial 1, Attribute 1 | 7 | 3126 = script 39, style 393, layout 638 |
| proxypass | Jint | L | 5.9 | 1170 | 661 | 3065 | Insertion 2, Initial 1 | 13 | 3028 = script 25, style 338, layout 579 |
| nodus | Jint | L | 6.8 | 578 | 940 | 1116 | Initial 9, Viewport 4, StyleSheets 2, Insertion 2 | 23 | 2456 = script 83, style 252, layout 455 |
| qsp | Jint | L | 4.6 | 607 | 845 | 772 | Initial 1, Attribute 1 | 4 | 3290 = script 92, style 603, layout 556 |
| vandle | Jint | L | 6.4 | 542 | 1151 | 884 | Initial 1 | 15 | 3755 = script 22, style 483, layout 799 |
| anvil | Jint | L | 5.0 | 438 | 569 | 416 | Initial 1 | 8 | 3709 = script 23, style 415, layout 512 |

What the numbers say:

- Full recalculations are few but expensive: on wikipedia, heise, orf and wordpress-news one `Insertion` under the body or one
  `Attribute` of the root or body (a script setting a class on `html` or `body`, as most sites do at start-up) styles the whole
  page again; wikipedia's longest task (17.6 s) holds the first style and such an attribute change: 27354 restyled elements,
  5.8 s style and 3.8 s layout. The next three long tasks of wikipedia restyle about 13700 elements each without a full
  recalculation (incremental updates that still reach most of the page).
- Style usually costs more than layout on the heavy pages (wikipedia 11.1 s against 7.7 s, heise 7.1 against 2.9 s, orf 8.7
  against 2.5 s); on the small pages layout is ahead.
- A large part of the longest tasks is neither script nor style nor layout (wikipedia: 7.9 of 17.6 s): parse, paint and raster
  of the first frames.

### Real sites with Script.IL

The same with `--engine il` (took 8 min). Script 0 ms: Script.IL reports no script time yet (see Google below).

| Site | Engine | Status | s | Style ms | Layout ms | Restyled elements | Full style recalcs | Long tasks | Longest task ms |
|---|---|---|---:|---:|---:|---:|---|---:|---|
| wikipedia | Script.IL | L | 21.8 | 9363 | 5620 | 82069 | Initial 1, StyleSheets 1, Insertion 1, Attribute 1 | 8 | 13193 = script 0, style 4901, layout 2702 |
| github | Script.IL | T | - | 19365 | 3308 | 6725 | Initial 1 | 4 | 23120 = script 0, style 16413, layout 3132 |
| microsoft-learn | Script.IL | L | 18.8 | 2455 | 1111 | 1679 | Initial 1, Insertion 1, Attribute 1 | 7 | 6124 = script 0, style 1851, layout 623 |
| heise | Script.IL | T | - | - | - | - | - | - | - |
| orf | Script.IL | T | - | 4282 | 2446 | 5989 | Initial 1, StyleSheets 1, Insertion 1, Attribute 1 | 8 | 7609 = script 0, style 1308, layout 1400 |
| wordpress-news | Script.IL | L | 17.6 | 4438 | 1407 | 4110 | Initial 1, Insertion 1, Attribute 1 | 13 | 7312 = script 0, style 3570, layout 764 |
| hacker-news | Script.IL | L | 8.2 | 591 | 797 | 782 | Initial 1 | 3 | 4400 = script 0, style 584, layout 716 |
| reddit | Script.IL | L | 2.6 | 422 | 406 | 22 | Initial 1 | 3 | 1478 = script 0, style 422, layout 401 |
| timelane | Script.IL | L | 8.4 | 991 | 2462 | 1578 | Initial 1, Attribute 1 | 5 | 3330 = script 0, style 498, layout 922 |
| proxypass | Script.IL | L | 23.1 | 2570 | 2249 | 2207 | Initial 1, Insertion 1 | 8 | 7565 = script 0, style 884, layout 1985 |
| nodus | Script.IL | L | 9.9 | 773 | 979 | 1116 | Initial 9, Viewport 4, StyleSheets 2, Insertion 2 | 29 | 2309 = script 0, style 199, layout 16 |
| qsp | Script.IL | L | 5.0 | 851 | 1026 | 772 | Initial 1, Attribute 1 | 5 | 3463 = script 0, style 850, layout 593 |
| vandle | Script.IL | L | 15.3 | 1078 | 4255 | 884 | Initial 1 | 9 | 6867 = script 0, style 892, layout 1801 |
| anvil | Script.IL | L | 5.9 | 394 | 758 | 416 | Initial 1 | 7 | 3816 = script 0, style 360, layout 647 |

Script.IL timed out on github, heise and orf (Jint on github only); on github its first style took 16.4 s of a 23.1 s task.
The restyled elements and full recalculations are the same as with Jint on most sites: they come from the pages' markup and
sheets, not from the script engine.

### Google sign-in, both identities and both engines

The `google-signin` line of `tests/bot-checks.txt` with `--firefox-mask --settle-seconds 8 --layout-metrics`, once with Jint
and once with `--engine il`: the own identity (lite flow) and the Firefox mask (the full sign-in app).

| Site | Engine | Status | s | Style ms | Layout ms | Restyled elements | Full style recalcs | Long tasks | Longest task ms |
|---|---|---|---:|---:|---:|---:|---|---:|---|
| google-signin | Jint | L | 6.8 | 357 | 424 | 520 | Initial 4, Insertion 2 | 7 | 3618 = script 220, style 305, layout 330 |
| google-signin | Jint, Firefox mask | L | 20.8 | 3155 | 4678 | 9996 | Attribute 2, Initial 1, StyleSheets 1 | 24 | 7104 = script 7098, style 808, layout 934 |
| google-signin | Script.IL | L | 17.4 | 355 | 291 | 350 | Initial 3, Insertion 1 | 3 | 3406 = script 0, style 354, layout 250 |
| google-signin | Script.IL, Firefox mask | L | 10.7 | 1177 | 1165 | 1219 | Initial 1, Attribute 1 | 3 | 4440 = script 0, style 1174, layout 606 |

With the Firefox mask Jint spends 7.1 s of its longest task in script (style 0.8 s and layout 0.9 s of it forced by the
script), 10000 restyled elements and two full recalculations for an attribute of the root or body. Script.IL reports no
script time at all (script 0 ms in every task, and the page's `ScriptMs` is 0): the own engine does not call
`IScriptHost.ScriptRan` yet, which the counters take the script time from (Jint's `JintRealm.Entered`/`Left`). Its tasks'
script part is therefore in "other"; a finding for the epic, not fixed here.

### Speedometer

A short run per engine, not the nightly's 45 minutes: `dotnet run --project tests/ManagedWebEngine.Benchmarks.Speedometer -c
Release -- tests/data/speedometer <folder> --total-minutes 5 --workload-seconds 30 --steps`, once more with `--engine il`.
Neither engine finishes a workload (score: none, 0 of 20; Chromium 6.9 and 7.7 in the same runs). The first obstacle per
workload, the first console error (the later workloads did not get their turn within the five minutes):

| Workload | Jint | Script.IL |
|---|---|---|
| TodoMVC-JavaScript-ES5 | timed out in 30.4 s: Uncaught TypeError: Property 'replaceChildren' of object is not a function | timed out in 30.4 s: Uncaught TypeError: element.replaceChildren is not a function |
| TodoMVC-JavaScript-ES6-Webpack-Complex-DOM | timed out in 30.4 s: Uncaught TypeError: Property 'click' of object is not a function | timed out in 30.4 s: Uncaught (in promise) TypeError: console.assert is not a function |
| TodoMVC-WebComponents | timed out in 30.5 s: Uncaught TypeError: Property 'importNode' of object is not a function | timed out in 30.4 s: Uncaught TypeError: document.importNode is not a function |
| TodoMVC-React-Complex-DOM | timed out in 30.4 s: Uncaught TypeError: Property 'click' of object is not a function | timed out in 30.5 s: TypeError: Cannot read properties of undefined (reading 'history') (http://127.0.0.1:31700/resources/todomvc/architecture-examples/react-complex/dist/index.html#/home:0) |
| TodoMVC-React-Redux | timed out in 30.5 s: Uncaught TypeError: Property 'click' of object is not a function | timed out in 30.5 s: Uncaught (in promise) TypeError: console.assert is not a function |
| TodoMVC-Backbone | timed out in 30.4 s: Uncaught TypeError: Property 'open' of object is not a function | timed out in 30.4 s: Uncaught TypeError: r.document.open is not a function |
| TodoMVC-Angular-Complex-DOM | timed out in 30.5 s: Uncaught TypeError: Property 'click' of object is not a function | timed out in 30.5 s: Uncaught (in promise) TypeError: console.assert is not a function |
| TodoMVC-Vue | timed out in 30.4 s: Uncaught TypeError: Property 'click' of object is not a function | timed out in 30.4 s: Uncaught ReferenceError: SVGElement is not defined |
| TodoMVC-jQuery | timed out in 30.4 s: Uncaught TypeError: Property 'open' of object is not a function | timed out in 30.4 s: Uncaught TypeError: c.open is not a function |
| TodoMVC-Preact-Complex-DOM | timed out in 10.0 s | timed out in 10.6 s: Uncaught (in promise) TypeError: console.assert is not a function |
| TodoMVC-Svelte-Complex-DOM | not run (5 min budget) | not run (5 min budget) |
| TodoMVC-Lit-Complex-DOM | not run (5 min budget) | not run (5 min budget) |
| NewsSite-Next | not run (5 min budget) | not run (5 min budget) |
| NewsSite-Nuxt | not run (5 min budget) | not run (5 min budget) |
| Editor-CodeMirror | not run (5 min budget) | not run (5 min budget) |
| Editor-TipTap | not run (5 min budget) | not run (5 min budget) |
| Charts-observable-plot | not run (5 min budget) | not run (5 min budget) |
| Charts-chartjs | not run (5 min budget) | not run (5 min budget) |
| React-Stockcharts-SVG | not run (5 min budget) | not run (5 min budget) |
| Perf-Dashboard | not run (5 min budget) | not run (5 min budget) |

Jint's "Property 'click' of object is not a function" is the runner's click on an element of the workload's frame; on four of
those workloads the own engine gets past the clicks and stops at `console.assert`, missing in its console, in the runner's
`didFinishLastIteration`. A full run per engine with the nightly's budget (`tests/run-autotest.sh
--speedometer --both-engines`) gives the workloads after TodoMVC-Preact.

### New benchmarks

`tests/run-benchmarks.sh <folder> --filter '*DesignToken*' '*RealmBenchmarks*' '*HtmlFragment*' '*StyleGc*'`, short job, only
generated pages. With nothing else of ours running, but the busy host: the error columns are wide.

| Benchmark | Mean | Allocated |
|---|---:|---:|
| DesignTokenBenchmarks FullStyle (full cascade of 1000 custom properties, var() everywhere, style attributes, :has, :nth-child, 300 cards) | 134 ms | 101 MB |
| DesignTokenBenchmarks SheetInsert (a small sheet added or removed, then style and layout) | 104 ms | 104 MB |
| DesignTokenBenchmarks BodyAppend (`body.appendChild` of a card or its removal, then style and layout) | 235 ms | 104 MB |
| HtmlFragmentBenchmarks DOMParser (100 cards parsed as a document) | 6.0 ms | 0.7 MB |
| HtmlFragmentBenchmarks innerHTML (100 cards parsed as a fragment, replacing a div's children) | 2.5 ms | 0.7 MB |
| RealmBenchmarks Jint (a window realm over a small document, one evaluation, disposed) | 73 ms | 7.3 MB |
| RealmBenchmarks Script.IL | 41 ms | 7.4 MB |

A sheet inserted and an element appended to the body cost about as much as the full cascade: both style the whole document
again (`StyleSheets`, `Insertion`), and about 100 MB are allocated per update on a page of 300 cards.

### The 50 ms of the style phase with the layout cache

`StyleGcBenchmarks` styles the page of `DomChangeBenchmarks` (2000 list items, 200 paragraphs) after a switched class, once on a
document that was never laid out and once on one that was (its nodes hold the box tree and the layout caches of #1478 and
#1479, 22 MB more heap after the last collection: 58 against 36 MB). The style update alone takes the same time and allocates
the same in both (20.3 against 19.1 ms, 27.8 MB each, 1500 against 1667 gen0 collections per 1000 updates). The garbage
collections the benchmark logs ("Style GC" lines in `summary.md`) include BenchmarkDotNet's own forced collections between
iterations, so their pause per update (26 against 27 ms) is no measure of the style phase; the counts of gen0 collections per
update are (87 in 33 updates against 129 in 53, the same rate).

So the style engine does not get slower on a laid-out document, and a larger heap alone does not make its collections more
expensive: the 50 ms are not in the cascade. They are narrowed down to what the page's pipeline counts as its style phase
around `UpdateStyles` (`RenderingPipeline.LayOut` measures from before `beforeStyle`, the style sheets' update, and the
animations' restore to after the animation timeline's update) or to the collections that the layout's allocations start and
that fall into the next style phase. The next step is a trace of the sample page with the runtime's GC events
(`dotnet-trace collect --providers Microsoft-Windows-DotNETRuntime:0x1:4` around the headless render, or an `EventListener`
on the GC keyword), which this session did not get to.

## Measure again

```
dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- tests/real-sites.txt artifacts/layout-1 --layout-metrics
grep '^google-signin' tests/bot-checks.txt > artifacts/google.txt
dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- artifacts/google.txt artifacts/google-1 --firefox-mask --settle-seconds 8 --layout-metrics
tests/run-benchmarks.sh artifacts/benchmarks-1 --filter '*DomChange*'
```

The numbers of #1613 per engine: the real sites and Google with `--engine il` once more, and the new benchmarks:

```
dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- tests/real-sites.txt artifacts/rs-il --layout-metrics --engine il
dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- artifacts/google.txt artifacts/google-il --firefox-mask --settle-seconds 8 --layout-metrics --engine il
tests/run-benchmarks.sh artifacts/benchmarks-1613 --filter '*DesignToken*' '*RealmBenchmarks*' '*HtmlFragment*' '*StyleGc*'
```

Each three times (folders `-1` to `-3`), on the same machine, nothing else running. The figures are in each `summary.md`
under "Style and layout" and in `results.json` (`evidence.layout` of every engine result); the benchmarks in `summary.md`.
