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

## Style through a builder, cascade without sorting (#1618)

Measured on 2027-01-01 in the agent container (8 logical cores): `main` at `09ea03281` against the ticket branch of #1618 at
`9bedce442`, one run each of `tests/run-benchmarks.sh <folder> --filter '*PipelineBenchmarks.Style*' '*DomChangeBenchmarks*'`
(the short job), nothing else running. One run each: read the times as a direction; the allocations hardly vary between runs.

What changed: `StyleComputer` collects an element's values in a mutable `StyleBuilder` (one property per init property of
`ComputedStyle`) and builds one record at the end, instead of a copy of the whole record per declared property and several
more at the end of `Compute`; the custom properties go in before that one record is built. The cascade finds the winner
per property in one pass, by the highest cascade key (origin and importance, context, style attribute, layer, specificity,
order, place in the block), instead of a sorted list of tuples per element and again per pseudo-element; the cascaded values,
their keys, the flow-relative mapping, the matched rules and the text of the presentational hints sit in buffers reused per
thread. `RuleSet.Match` fills that list without LINQ (a rule sits in one bucket; only a class named twice is looked up once).
`Equals` of two `ComputedStyle` records stops at the first different property (the compiler's record equality); it had
allocated 336 bytes per comparison because `GridTrackList.Equals` compared the two `auto` track lists item by item with
LINQ even when they were the same object, and now returns at once for the same object.

`PipelineBenchmarks.Style`, the full cascade of a page:

| Page | main: mean | main: allocated | #1618: mean | #1618: allocated | Allocated, #1618 / main |
|---|---:|---:|---:|---:|---:|
| generated/table-2000-rows | 167.8 ms | 319.0 MB | 65.5 ms | 17.9 MB | 0.06 |
| generated/paragraphs-10000 | 170.6 ms | 283.5 MB | 123.3 ms | 51.5 MB | 0.18 |
| generated/deep-nesting-200 | 2.4 ms | 2.9 MB | 1.1 ms | 0.48 MB | 0.16 |
| scroll/fixed-height-table | 7.2 ms | 5.1 MB | 1.3 ms | 0.55 MB | 0.11 |
| generated/rules-5000 | 11.4 ms | 10.0 MB | 9.2 ms | 3.6 MB | 0.36 |
| basics/article | 0.61 ms | 0.44 MB | 0.23 ms | 0.16 MB | 0.37 |
| All 142 pages, sum | 435.6 ms | 706 MB | 238.0 ms | 101 MB | 0.14 |

Per restyled element, on the pages with many elements: 10,000 paragraphs (30,000 elements: p, b, i) from 9.7 KB to 1.8 KB,
2,000 table rows (10,000 elements: a row and its four cells) from about 33 KB to 1.8 KB. The median page allocates 0.38 of before and
takes 0.56 of the time: on a small page the fixed part of a style update weighs more than its few elements (the benchmark's
style update builds the rule set of the user-agent and author sheets again); `rules-5000` is mostly that rule set.

What one restyled element allocates now, measured with `GC.GetAllocatedBytesForCurrentThread` around the steps of
`AngleSharpStyleEngine.Compute` (a page of 3,000 paragraphs with b and i, user-agent sheet only, Debug build, about 1.9 KB
in all):

| Part | Bytes per element |
|---|---:|
| The `ComputedStyle` record itself (about 200 properties) | 1,400 |
| Matching the rules (`SelectorMatcher`, the user-agent rules) | 224 |
| The rest of `StyleComputer.Compute` (lengths, lists of single values) | about 170 |
| `ElementStyle` | 72 |
| `VarSubstitution.Substitute` | 32 |
| Cascade, presentational hints, pseudo-element checks, comparison with the old style | 0 |

Before the rework of this ticket, the same page took 3.3 KB per element after the builder: the matcher's `foreach` over the
compounds' list interface (an enumerator per compound tested, 550 bytes), the comparison with the old style (336 bytes, see
above), the specificity computed per declaration with enumerators (106 bytes), a `StringBuilder` of the presentational hints
(104 bytes), closures of the pseudo-element checks and an empty dictionary for a missing keyframe overlay. The record is the
floor as long as its public form stays (#1618 keeps it; grouped fields would be a change of the contract).

`DomChangeBenchmarks` (the page of "Micro-benchmarks" above):

| Change | main: mean | main: allocated | #1618: mean | #1618: allocated |
|---|---:|---:|---:|---:|
| Typing | 6.1 ms | 0.51 MB | 6.8 ms | 0.51 MB |
| ListInsert | 188.7 ms | 163.1 MB | 170.0 ms | 111.0 MB |
| ClassToggle | 148.5 ms | 29.5 MB | 118.1 ms | 5.3 MB |

ClassToggle restyles the 2000 list items: its allocation falls to 0.18, its time by a fifth (the style update is not the
larger part of it). Typing restyles nothing. ListInsert's allocation is mostly layout (the 1000 items after the insert).

## Measure again

```
dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- tests/real-sites.txt artifacts/layout-1 --layout-metrics
grep '^google-signin' tests/bot-checks.txt > artifacts/google.txt
dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- artifacts/google.txt artifacts/google-1 --firefox-mask --settle-seconds 8 --layout-metrics
tests/run-benchmarks.sh artifacts/benchmarks-1 --filter '*DomChange*'
```

Each three times (folders `-1` to `-3`), on the same machine, nothing else running. The figures are in each `summary.md`
under "Style and layout" and in `results.json` (`evidence.layout` of every engine result); the benchmarks in `summary.md`.
