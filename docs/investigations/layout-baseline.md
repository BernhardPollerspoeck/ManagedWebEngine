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
Both sides are without the parse caches of #1617 (the section below), which landed on `main` after this measurement.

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

## After the walks over the whole page (#1620)

Measured on 2027-01-01 in the agent container, `main` at `09ea03281` against the ticket branch of #1620 (Release, one run
each with the short job, nothing else running): `tests/run-benchmarks.sh <folder> --filter '*DomChange*Typing*'`.

| Change | main: mean | main: allocated | #1620: mean | #1620: allocated |
|---|---:|---:|---:|---:|
| Typing (style and layout) | 24.35 ms | 870 KB | 1.62 ms | 203 KB |

What #1620 takes out after a small layout: the placement of the out-of-flow boxes walks only the subtrees that hold one (a
bit per fragment, found once, as fragments are immutable and unchanged subtrees keep theirs) and takes a box placed for the
same placeholder in the same containing block as it was; the document's size takes the cached extent of every subtree
without out-of-flow and transformed boxes; the scroll containers and the query containers' sizes are collected only in the
subtrees that hold one (the scroll containers a second time only where clamping changed an offset). `getComputedStyle`
styles the page without a layout; it lays out only when a value that depends on layout is read (width and height other than a
length, the percentage and calc() insets of a positioned box, as Chrome), or the page has query containers.

The per-change figures of the sample page (`IncrementalLayoutSample.html`, the table of #1479) were not measured again: the
headless host's `render` writes its frame before the page's `?start=N` changes have run (no
`incremental-layout-sample: done` in the console), so the difference of two runs says nothing. The micro-benchmark above is
the same change (one character more in the text field) on the same kind of page.

## Parse caches of the style engine (#1617)

The style attribute, the presentational hints and every `var()` substitution are parsed once per text (caches per style
engine, contracts.md 9.151); an element's custom properties refer to its parent's map instead of copying it; the quirks
buckets are built once per rule set.

### Benchmark with design tokens (`StyleCacheBenchmarks`)

A generated page (`tests/ManagedWebEngine.Benchmarks/StyleCacheBenchmarks.cs`): 600 custom properties on `:root`, a dark
theme that redeclares some on every second section, 120 rules with `var()` in nearly every property, 1200 elements with
the same `style` attribute with a custom property, table cells with `align`/`valign` and list items with `type`. A full
cascade (`SetStyleSheets` + `UpdateStyles`), BenchmarkDotNet short job, Release, `main` at `09ea03281` → the ticket branch:

| | Mean | Allocated |
|---|---:|---:|
| main | 334.6 ms (± 45.6) | 231.88 MB |
| #1617 | 149.4 ms (± 1.1) | 96.17 MB |

The run of `main` overlapped with a build on the same 2 cores (its spread is large); the allocation does not depend on
that: 58 % less per full cascade.

### Real sites: wikipedia and github (`--layout-metrics`)

`dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- <wikipedia and github of tests/real-sites.txt> <folder>
--layout-metrics --site-seconds 60`, one run each, `main` then the branch; both overlapped with the automated tests on the
same 2 cores, so the times are high and only roughly comparable. Before → after:

| Site | Style recalcs | Style ms | Layouts | Layout ms | StyleLayout tasks | their ms | longest ms |
|---|---:|---:|---:|---:|---:|---:|---:|
| wikipedia | 6 → 6 | 8615 → 7847 | 5 → 5 | 5102 → 5333 | 5 → 5 | 19756 → 19584 | 13091 → 13041 |
| github | 8 → 8 | 9070 → 7441 | 7 → 7 | 2665 → 2264 | 4 → 3 | 12345 → 10685 | 10251 → 9504 |

Style time drops by 9 % (wikipedia) and 18 % (github); the real-site runner reports no allocation (the benchmark above
does). What is left of the style time on these pages is mostly selector matching and building the computed style, both
their own tickets.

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

The same with `--engine il` (took 5.5 min), measured again after Script.IL reports its script time (#1613: the realm's
outermost jobs call `IScriptHost.ScriptRan` as Jint's do; before, every Script.IL task showed script 0 ms).

| Site | Engine | Status | s | Style ms | Layout ms | Restyled elements | Full style recalcs | Long tasks | Longest task ms |
|---|---|---|---:|---:|---:|---:|---|---:|---|
| wikipedia | Script.IL | L | 20.5 | 8852 | 5618 | 82069 | Initial 1, StyleSheets 1, Insertion 1, Attribute 1 | 11 | 12494 = script 35, style 4509, layout 2537 |
| github | Script.IL | T | - | 6669 | 2142 | 6771 | Initial 1, StyleSheets 1 | 9 | 8472 = script 27, style 5221, layout 1744 |
| microsoft-learn | Script.IL | L | 9.3 | 1292 | 541 | 1679 | Initial 1, Insertion 1, Attribute 1 | 10 | 3332 = script 70, style 953, layout 356 |
| heise | Script.IL | L | 21.9 | 9533 | 2647 | 31700 | Initial 2, Insertion 2, StyleSheets 1 | 17 | 7049 = script 130, style 4330, layout 955 |
| orf | Script.IL | L | 20.0 | 6176 | 1124 | 9388 | Initial 2, StyleSheets 2, Insertion 2, Attribute 1 | 21 | 4177 = script 3902, style 0, layout 0 |
| wordpress-news | Script.IL | L | 12.3 | 4160 | 1060 | 4110 | Initial 1, Insertion 1, Attribute 1 | 13 | 4486 = script 1324, style 2054, layout 523 |
| hacker-news | Script.IL | L | 3.2 | 252 | 373 | 782 | Initial 1 | 3 | 1777 = script 27, style 250, layout 355 |
| reddit | Script.IL | L | 1.4 | 144 | 226 | 22 | Initial 1 | 2 | 838 = script 51, style 0, layout 0 |
| timelane | Script.IL | L | 5.5 | 868 | 1272 | 1578 | Initial 1, Attribute 1 | 7 | 2446 = script 64, style 432, layout 589 |
| proxypass | Script.IL | L | 5.8 | 1070 | 617 | 2614 | Initial 1, Insertion 1 | 12 | 2378 = script 38, style 328, layout 535 |
| nodus | Script.IL | L | 7.8 | 609 | 887 | 1116 | Initial 9, Viewport 4, StyleSheets 2, Insertion 2 | 19 | 1964 = script 32, style 282, layout 430 |
| qsp | Script.IL | L | 3.7 | 573 | 795 | 772 | Initial 1, Attribute 1 | 3 | 2487 = script 65, style 572, layout 489 |
| vandle | Script.IL | L | 5.5 | 561 | 1234 | 884 | Initial 1 | 16 | 2918 = script 27, style 502, layout 729 |
| anvil | Script.IL | L | 4.0 | 327 | 575 | 416 | Initial 1 | 8 | 2732 = script 36, style 298, layout 493 |

Script.IL timed out on github only, as Jint. The restyled elements and full recalculations are the same as with Jint on most
sites: they come from the pages' markup and sheets, not from the script engine (heise restyles more with Script.IL, 31700
against 18465, with one more Initial and Insertion: its scripts get further). orf's longest task is script (3.9 s), as Jint's
second longest (5.0 s).

### Google sign-in, both identities and both engines

The `google-signin` line of `tests/bot-checks.txt` with `--firefox-mask --settle-seconds 8 --layout-metrics`, once with Jint
and once with `--engine il`: the own identity (lite flow) and the Firefox mask (the full sign-in app).

| Site | Engine | Status | s | Style ms | Layout ms | Restyled elements | Full style recalcs | Long tasks | Longest task ms |
|---|---|---|---:|---:|---:|---:|---|---:|---|
| google-signin | Jint | L | 6.8 | 357 | 424 | 520 | Initial 4, Insertion 2 | 7 | 3618 = script 220, style 305, layout 330 |
| google-signin | Jint, Firefox mask | L | 20.8 | 3155 | 4678 | 9996 | Attribute 2, Initial 1, StyleSheets 1 | 24 | 7104 = script 7098, style 808, layout 934 |
| google-signin | Script.IL | L | 8.0 | 361 | 309 | 350 | Initial 3, Insertion 1 | 6 | 3194 = script 3194, style 0, layout 0 |
| google-signin | Script.IL, Firefox mask | L | 10.2 | 1094 | 1196 | 1219 | Initial 1, Attribute 1 | 5 | 4318 = script 1083, style 1091, layout 634 |

With the Firefox mask Jint spends 7.1 s of its longest task in script (style 0.8 s and layout 0.9 s of it forced by the
script), 10000 restyled elements and two full recalculations for an attribute of the root or body. Script.IL's rows are of the
second measurement, with its script time: its longest task of the own identity is script only (3.2 s), with the mask script,
style and layout about a third each (1.1, 1.1 and 0.6 s of 4.3 s).

### Speedometer

Per engine all 20 workloads, each in a fresh page with 15 s instead of the nightly's 120 s (the obstacles come in the first
seconds; with the nightly's budget the run takes 45 min per engine): `dotnet run --project
tests/ManagedWebEngine.Benchmarks.Speedometer -c Release -- tests/data/speedometer <folder> --total-minutes 8
--workload-seconds 15 --steps`, once more with `--engine il`. Neither engine finishes a workload (score: none, 0 of 20;
Chromium 7.9 and 7.8 in the same runs). The first obstacle per workload, the first console error of the engine's page:

| Workload | Jint | Script.IL |
|---|---|---|
| TodoMVC-JavaScript-ES5 | timed out in 15.4 s: Uncaught TypeError: Property 'replaceChildren' of object is not a function | timed out in 15.4 s: Uncaught TypeError: element.replaceChildren is not a function |
| TodoMVC-JavaScript-ES6-Webpack-Complex-DOM | timed out in 15.4 s: Uncaught TypeError: Property 'click' of object is not a function | timed out in 15.4 s: Uncaught (in promise) TypeError: console.assert is not a function |
| TodoMVC-WebComponents | timed out in 15.5 s: Uncaught TypeError: Property 'importNode' of object is not a function | timed out in 15.4 s: Uncaught TypeError: document.importNode is not a function |
| TodoMVC-React-Complex-DOM | timed out in 15.4 s: Uncaught TypeError: Property 'click' of object is not a function | timed out in 15.5 s: TypeError: Cannot read properties of undefined (reading 'history') |
| TodoMVC-React-Redux | timed out in 15.4 s: Uncaught TypeError: Property 'click' of object is not a function | timed out in 15.5 s: Uncaught (in promise) TypeError: console.assert is not a function |
| TodoMVC-Backbone | timed out in 15.4 s: Uncaught TypeError: Property 'open' of object is not a function | timed out in 15.4 s: Uncaught TypeError: r.document.open is not a function |
| TodoMVC-Angular-Complex-DOM | timed out in 15.4 s: Uncaught TypeError: Property 'click' of object is not a function | timed out in 15.4 s: no console error |
| TodoMVC-Vue | timed out in 15.4 s: Uncaught TypeError: Property 'click' of object is not a function | timed out in 15.5 s: Uncaught ReferenceError: SVGElement is not defined |
| TodoMVC-jQuery | timed out in 15.4 s: Uncaught TypeError: Property 'open' of object is not a function | timed out in 15.5 s: Uncaught TypeError: c.open is not a function |
| TodoMVC-Preact-Complex-DOM | timed out in 15.4 s: The script ran longer than the time limit and was stopped. | timed out in 15.6 s: Uncaught (in promise) TypeError: console.assert is not a function |
| TodoMVC-Svelte-Complex-DOM | timed out in 15.4 s: Uncaught TypeError: Property 'initCustomEvent' of object is not a function | timed out in 15.6 s: Uncaught (in promise) TypeError: console.assert is not a function |
| TodoMVC-Lit-Complex-DOM | timed out in 15.5 s: Uncaught TypeError: Cannot read properties of null (reading 'shadowRoot') | timed out in 15.5 s: Uncaught (in promise) TypeError: expression.importNode is not a function |
| NewsSite-Next | timed out in 15.4 s: an error without message in React's framework chunk, at o | timed out in 15.6 s: SyntaxError: Failed to execute 'measure' on 'Performance': The mark 'navigationStart' does not exist. |
| NewsSite-Nuxt | timed out in 15.4 s: no console error | timed out in 15.4 s: [nuxt] error caught during app initialization ReferenceError: SVGElement is not defined |
| Editor-CodeMirror | timed out in 15.5 s: Uncaught TypeError: Property 'click' of object is not a function | timed out in 15.4 s: Uncaught TypeError: this.dom.ownerDocument.hasFocus is not a function |
| Editor-TipTap | timed out in 15.5 s: Uncaught TypeError: Property 'click' of object is not a function | timed out in 15.5 s: Uncaught TypeError: view.root.elementFromPoint is not a function |
| Charts-observable-plot | timed out in 15.5 s: Uncaught TypeError: Property 'click' of object is not a function | timed out in 15.4 s: Uncaught (in promise) TypeError: console.assert is not a function |
| Charts-chartjs | timed out in 15.4 s: Uncaught TypeError: Property 'click' of object is not a function | timed out in 15.5 s: Uncaught TypeError: Cannot read properties of undefined (reading 'getComputedStyle') |
| React-Stockcharts-SVG | timed out in 15.4 s: Uncaught TypeError: Property 'click' of object is not a function | timed out in 15.4 s: TypeError: Cannot read properties of undefined (reading 'length') |
| Perf-Dashboard | timed out in 15.4 s: no console error | timed out in 15.5 s: no console error |

Jint stops on 10 of the 20 workloads at the same place: "Property 'click' of object is not a function", the runner's click
on an element of the workload's frame (`benchmark-runner.mjs`). Script.IL gets past those clicks and stops at what the own
engine still lacks: `console.assert` in the runner's `didFinishLastIteration` (five workloads), `SVGElement`,
`document.importNode`, `document.open`, `replaceChildren`, `hasFocus`, `elementFromPoint`, a `performance.measure` with the
navigationStart mark. Both share `replaceChildren` (TodoMVC-JavaScript-ES5), `importNode` (WebComponents) and `open`
(Backbone, jQuery).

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
#1479, 22 MB more heap after the last collection: 58 against 36 MB). Measured alone, the style update takes the same time and
allocates the same in both (20.3 against 19.1 ms, 27.8 MB each): the cascade itself does not get slower.

The trace with the runtime's GC events shows where the time goes when layout runs between the style updates, as in the
engine. `dotnet run --project tests/ManagedWebEngine.Benchmarks -c Release -- --style-gc-trace` switches the class 60 times
(after 10 warm-up switches) and listens to the GC events of its own process (an `EventListener` on the GC keyword of
`Microsoft-Windows-DotNETRuntime`: `GCStart` with its generation, the threads' suspension and restart); each collection and
its pause is assigned to the phase it falls in. Three runs:

| Run | Style ms per switch | Layout ms per switch | GCs in style (gen0/1/2) | GC pause in style, ms per switch | GCs in layout (gen0/1/2) | GC pause in layout, ms per switch | Heap after, MB |
|---|---:|---:|---|---:|---|---:|---:|
| styled only | 15.5 | 0.0 | 103/0/0 | 0.50 | 0/0/0 | 0.00 | 12 |
| styled and laid out | 22.1 | 8.2 | 99/4/0 | 5.63 | 4/0/0 | 0.21 | 38 |
| styled only | 15.8 | 0.0 | 103/0/0 | 0.52 | 0/0/0 | 0.00 | 12 |
| styled and laid out | 21.8 | 8.4 | 99/4/0 | 5.79 | 4/0/0 | 0.22 | 38 |
| styled only | 16.8 | 0.0 | 103/0/0 | 0.55 | 0/0/0 | 0.00 | 12 |
| styled and laid out | 21.0 | 8.3 | 97/5/0 | 5.68 | 6/0/0 | 0.31 | 37 |

**Cause:** with a laid-out document the style phase takes 4 to 7 ms more per switch, and 5.1 to 5.3 ms of it are GC pause in
the style phase: gen1 collections (4 to 5 in 60 switches, none without layout) at about 75 ms each, against 0.5 ms of gen0
pause per switch without layout. The style update allocates most (28 MB per switch, about 1.7 gen0 collections), so the
collections that the layout's allocations bring due fall into the next style phase, and a gen1 collection has to mark the live
box tree and layout caches (26 MB more heap). The style phase pays for the layout's heap, not for its own work; that is why
server GC and a larger gen0 budget did not change it, and why the difference on the sample page (about 50 ms per switched
class, one gen1 collection in most of its style phases) is a multiple of the per-switch figure here. What helps is allocating
less in the style update (28 MB for 2000 restyled elements) and keeping the layout's long-lived data small; both are work of
the epic's other tickets.

### What the counting costs

The ticket's open point: the counters are on without an option if they cost at most 2 %. `DomChangeBenchmarks` on `main`
at `09ea03281` (a worktree of origin/main, the base of the branch) and on the branch, twice each in turn, short job:

| Change | main, run 1 | main, run 2 | branch, run 1 | branch, run 2 | allocated |
|---|---:|---:|---:|---:|---:|
| Typing | 4.7 ms | 3.3 ms | 4.5 ms | 3.9 ms | 0.5 MB |
| ListInsert | 135.5 ms | 139.3 ms | 163.2 ms | 140.5 ms | 163 MB |
| ClassToggle | 104.6 ms | 155.9 ms | 154.6 ms | 153.3 ms | 29.5 MB |

The runs of one side spread by up to 50 % on the busy host, far more than 2 %; the branch is within the spread of `main` in
every case, and the allocations are the same (ClassToggle 30249.63 KB in all four runs; the other two differ only in one run on
`main`): the counting allocates nothing. What the counting adds is fixed
and small against a style update: per update a few additions and the struct `StyleUpdateStats`, per subtree mark of a node two
type checks, per long task one entry in a priority queue of 20. So the counters stay on without an option; a machine without
other load can measure the 2 % with the same commands.

## DOMParser and innerHTML (#1621)

`MarkupParseBenchmarks` (`tests/run-benchmarks.sh artifacts/benchmarks --filter '*MarkupParse*'`): the parses the script
host makes for `DOMParser.parseFromString` and for `innerHTML`, on one TodoMVC item as Speedometer's Adding100Items parses
it and on a list of 100 of them. Before: `main` at `09ea03281`, with the same workloads as the script host made them there
(the string's UTF-8 with encoding sniffing, a new AngleSharp parser per call, a scratch document and a holder fragment per
fragment, a walk for the scripts afterwards). After: the string parsed as it is, one parser per thread and scripting state,
the fragment's context elements kept, nodes built straight into the result fragment, subtrees built detached and inserted
once, the scripts marked as they are created. Short job, in process, one after the other in the same container (2 CPUs,
other work running), so the times are rough; the allocations are exact.

| Benchmark | Before | After | Allocated before | Allocated after |
|---|---:|---:|---:|---:|
| DOMParser, one item | 336 us | 310 us | 42.5 KB | 18.9 KB |
| DOMParser, 100 items | 5.69 ms | 4.30 ms | 928.5 KB | 849.0 KB |
| innerHTML, one item | 97 us | 60 us | 45.7 KB | 15.3 KB |
| innerHTML, 100 items | 1.91 ms | 1.72 ms | 880.5 KB | 850.1 KB |

The fixed cost per call (parser, browsing context, scratch document, the UTF-8 round trip) is gone: about 25 to 30 KB less
per call, which is what the small parses of Adding100Items pay. What is left is AngleSharp's own tree and our copy of it;
that goes only with the own tree builder.

`HtmlFragmentBenchmarks` of #1613 (100 cards) now parses as the script host does since #1621: the string as it is, the
fragment built straight into a `DocumentFragment` that replaces the div's children (`ReplaceAll`). Allocated: DOMParser
704.5 KB, innerHTML 704.8 KB (before, in the table of #1613: 0.7 MB each). For these large parses the fixed cost per call
is a small share, so the allocations hardly change. The times of this run (12.95 ms with a spread of ±43 ms, and 5.58 ms
with ±25 ms) came on a busy host and cannot be compared with the 6.0 and 2.5 ms of #1613; rerun them on a quiet machine.

## After incremental style sheets (#1616)

A sheet appended at the end of the order, or one rule inserted or deleted through CSSOM, no longer drops the rule set and
restyles the whole document: the rule set is extended (or built again for a rule inside the order) and only the elements in
the buckets of the new or removed rules (id, class, tag) are restyled. A sheet inserted in the middle, removed or disabled,
`@import`, `@layer`, `@keyframes`, universal, `:has()` and shadow-crossing rules still restyle the whole tree
(`@font-face` and `@page` do not: the cascade never reads them); the style engine keeps the reason
(`LastFullRestyleReason`, for tests; the real-sites summary has no column for it yet). The document keeps its style and
link elements as they are inserted and removed, so collecting its sheets no longer walks the document.

`dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- <wikipedia and heise> <folder> --layout-metrics`,
main (09ea03281) then the branch at 44141ed43 (a style or link element a script inserts no longer marks its parent's whole
subtree: only its siblings and the parent alone), one run each, back to back on the same 2 cores with nothing else running:

| Site | Style recalcs | Style ms | Layouts | Layout ms | StyleLayout tasks | their ms | longest ms |
|---|---:|---:|---:|---:|---:|---:|---:|
| wikipedia | 5 → 5 | 10539 → 8328 | 4 → 4 | 5171 → 5392 | 4 → 4 | 23282 → 20287 | 16609 → 13981 |
| heise | 8 → 13 | 8408 → 7255 | 6 → 11 | 2691 → 3949 | 5 → 10 | 13919 → 14280 | 8515 → 8421 |

Wikipedia's style time drops by about a fifth and its longest style and layout task from 16.6 to 14.0 s; the number of
recalculations stays. heise recalculates more often in the same settle time, each one cheaper (style time 8.4 → 7.3 s in
13 instead of 8). One run each, so the figures move by some 10 % from run to run (the runs of earlier states
gave 8215 → 7798 and 9509 → 8865 style ms for wikipedia). The long recalculations that remain come from DOM changes (the
ticket for exact invalidation on DOM changes), from sheets that arrive before others (linked sheets and their @import
targets load in any order, which restyles the whole document), or from the first styling of the page. Which of these it
is needs the reason in the measurement.

Correctness at 44141ed43: the WPT reftests with `--gate` 0 regressions (two pages whose render process ended in the full
run passed three times with `--only`; `css/filter-effects/filter-effect-remove-unattached.html`, which an earlier run
listed, fails alone on main 09ea03281 as well and passed in this run), the reference pages 115 of 115 unchanged (without
`animations/` and `print/`; the two `webgpu/` pages differ only because the container has no GPU adapter), `css/cssom/`
and `css/cssom-view/` 0 regressions, Acid2 passed.

## Faster selector matching (#1619)

Measured on 2027-01-01 in the agent container: the ticket branch of #1619 before its change (`f65b79018~1`, i.e. `main`)
against its commit `f65b79018` (the ancestor Bloom filter in the style traversal, the index cache of `:nth-child()` and its
kin per parent, `:default` without a search of the document, `:has()` without allocation per element, its compound's other
keys tested first and its results cached per style run). One run each, one after the other, nothing else running: read the
numbers as a direction, not as a median. The design-token page of the measurement ticket (#1613) was not on `main` then, so
the page is a generated one (the design-token benchmark after the merge of `main` follows below): 8 sections of 400 list items each under 400 descendant rules of 200 themes (`.theme-N .token-N`,
`.theme-N > .row .swatch-N`), 300 cards with `:has(img)`, `:has(> .badge)` and `:has(+ .card .note)`, `:nth-child(2n+1)`,
`:nth-child(3n of .on)`, `:nth-last-child(-n+3)`, `:nth-of-type(5n)` and `form :default` on a button and a checkbox in every
card. The page is checked in as `docs/investigations/selector-matching/style-page.html`; it is served from localhost and run
as a site list of one line (the real-site runner takes only http and https). GitHub is the `github` line of
`tests/real-sites.txt`.

```
python3 -m http.server 8619 --bind 127.0.0.1 --directory docs/investigations/selector-matching &
printf 'stylebench http://127.0.0.1:8619/style-page.html\n' > artifacts/style-page.txt
grep '^github' tests/real-sites.txt > artifacts/github.txt
dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- artifacts/style-page.txt artifacts/style-1 --layout-metrics
dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- artifacts/github.txt artifacts/github-1 --layout-metrics
```

| Site | Run | Style recalcs | Style ms | Layouts | Layout ms | StyleLayout tasks | their ms | longest ms |
|---|---|---:|---:|---:|---:|---:|---:|---:|
| generated page | before | 2 | 1247 | 1 | 988 | 1 | 2792 | 2792 |
| generated page | #1619 | 2 | 818 | 1 | 981 | 1 | 2277 | 2277 |
| github | before | 5 | 8569 | 4 | 2469 | 4 | 14270 | 10342 |
| github | #1619 | 8 | 4099 | 7 | 2241 | 3 | 7593 | 6922 |

- The generated page's style time falls by a third (1247 to 818 ms) with the same recalcs and layouts; its layout is
  unchanged, as it should be.
- GitHub loaded in both runs (in #1477 it timed out three times). Its style ms halve (8569 to 4099) although the run after the
  change made 8 recalcs instead of 5 (the live page loads differently from run to run); the longest style and layout task
  falls from 10.3 to 6.9 s.

The design-token benchmark of #1613 (`DesignTokenBenchmarks`), measured on 2027-01-02 after `main` with #1613 and #1617 was
merged into the branch: `origin/main` at `557546e82` against the branch at `78f7dffdd`, each twice in turn with
`tests/run-benchmarks.sh <folder> --filter '*DesignTokenBenchmarks*' --iterationCount 12` (the short job's 3 iterations
spread too much on the 2 cores: single runs of BodyAppend gave 154 to 293 ms on either side). Mean of the two runs each:

| Operation | `main`: mean | #1619: mean | `main`: allocated | #1619: allocated |
|---|---:|---:|---:|---:|
| FullStyle | 46.1 ms (47.4, 44.7) | 48.7 ms (47.9, 49.6) | 52.8 MB | 52.1 MB |
| SheetInsert | 54.8 ms (53.6, 56.0) | 54.3 ms (55.3, 53.3) | 55.5 MB | 54.8 MB |
| BodyAppend | 158.7 ms (156.9, 160.6) | 146.5 ms (138.0, 154.9) | 55.3 MB | 54.5 MB |

On this page the change is within the spread: its style is dominated by the 1000 custom properties and their var() (the
parse caches of #1617), it has only a few :has() and :nth-child() rules and no long descendant chains, and its 300 cards are
short lists. The selector work pays where the generated page above and GitHub have it: many descendant rules, :has() over
large content and long lists.

Correctness, run by hand on the branch: the WPT reftests with `--gate` against `baseline.txt` over `css/selectors/` (the
`:has()` pages included), `css/css-lists/`, `css/css-nesting/`, `css/css-conditional/`, `css/css-content/`,
`css/CSS2/generated-content/`, `css/CSS2/tables/` and `css/css-ui/`: no regression (one page of `css/selectors/`,
`caret-color-visited-inheritance.html`, timed out in the batch and passes alone), 16 pages of `css/CSS2/tables/` newly
passed. Acid2 passes with `--gate`. The reference pages: 117 of 133 unchanged; `webgpu/cube` and `webgpu/triangle` differ
only for lack of a WebGPU adapter, the two animation pages are shot per time, 12 have no reference yet, as on `main`.

## Measure again

```
dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- tests/real-sites.txt artifacts/layout-1 --layout-metrics
grep '^google-signin' tests/bot-checks.txt > artifacts/google.txt
dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- artifacts/google.txt artifacts/google-1 --firefox-mask --settle-seconds 8 --layout-metrics
tests/run-benchmarks.sh artifacts/benchmarks-1 --filter '*DomChange*'
tests/run-benchmarks.sh artifacts/benchmarks-1 --filter '*StyleCacheBenchmarks*'
```

The numbers of #1613 per engine: the real sites and Google with `--engine il` once more, and the new benchmarks:

```
dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- tests/real-sites.txt artifacts/rs-il --layout-metrics --engine il
dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- artifacts/google.txt artifacts/google-il --firefox-mask --settle-seconds 8 --layout-metrics --engine il
tests/run-benchmarks.sh artifacts/benchmarks-1613 --filter '*DesignToken*' '*RealmBenchmarks*' '*HtmlFragment*' '*StyleGc*'
dotnet run --project tests/ManagedWebEngine.Benchmarks -c Release -- --style-gc-trace
```

Each three times (folders `-1` to `-3`), on the same machine, nothing else running. The figures are in each `summary.md`
under "Style and layout" and in `results.json` (`evidence.layout` of every engine result); the benchmarks in `summary.md`.

## After the fine style invalidation (#1615)

The style engine's count of restyled elements (`AngleSharpStyleEngine.RestyledElements`) per change on the page of
`DomChangeBenchmarks` (a form, 2000 list items with a bold word each, 200 paragraphs with two inline elements each),
measured with `DomChangeInvalidationTests.The_dom_change_benchmark_restyles_the_changed_item_only`
(`tests/ManagedWebEngine.Css.AngleSharp.Tests`), which builds the same page and sheet; before on `main` at `09ea03281`,
after on the ticket branch. The counts do not depend on the machine.

| Change | Restyled before | Restyled after |
|---|---:|---:|
| ClassToggle (`active` on) | 2000 | 2 |
| ClassToggle (`active` off) | 2000 | 2 |
| ListInsert (the item inserted) | 4602 | 1 |
| ListInsert (the item removed) | 4601 | 0 |

- Before, a class switch restyled the item with its subtree and every following item with its subtree (the sibling
  rule), about 1000 items and their bold words; an insert or a removal restyled the list with all its items and the 200
  paragraphs after it.
- After, the class switch restyles the item (`.active` is a subject) and its bold word, which inherits the new colour and
  weight; the inserted item is styled alone, a removal restyles nothing: the page has no structural rule (`:nth-*`,
  `:first/last/only-*`, `+`, `~`) that could match a list item (the user-agent sheet's `summary:first-of-type` counts only
  where a summary is among the children), no `:empty` and no `:has()`.
- Still coarse: an attribute no selector uses still restyles its element (presentational hints, `attr()`), and `lang`, `dir`,
  `disabled`, `contenteditable`, `inert`, a table's `border` and `cellpadding` and the body's link colours restyle its
  subtree; a shadow host, a slotted element, the siblings of a shadow host and, where a shadow tree's rules use
  `:host-context()`, every changed element restyle their subtree; sheet changes restyle everything (their own ticket).
  Details in `docs/architecture/contracts.md` 9.154.
- The benchmark times were not measured again for this ticket.

## The first rendering in tasks of its own (#1649)

Before, the task that showed a new document parsed its inline sheets, styled the whole document (`InstallDocument`, the
`Initial` recalculation), ran its parser-blocking scripts and, at its end, laid it out and painted the first frame: on
wikipedia one task of 10.8 s (#1624). Now (contracts.md 9.157):

- `BrowsingContext.ShowDocumentAsync` yields to the engine thread (`Task.Yield`) after the sheets are loaded and the inline
  sheets parsed, so the first style runs in a task of its own, not in the one that parsed the sheets (the HTML parse runs off
  the engine thread already, `Task.Run`). The parse of an inline sheet now counts as the task's parse time.
- The first rendering update of a new top-level document that needs style or layout queues an empty task and returns, and
  so does every rendering update until that task ran; the rendering update after it lays out and paints. What was queued
  before it (input, network, timers) runs first. Only on the engine thread.

The first screen is not styled and laid out first: that would need an incremental style and layout (their own tickets).

### Measurement

`dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- <wikipedia, github and heise of tests/real-sites.txt>
<folder> --layout-metrics --engine il`, three runs on `main` (`cc2962e30`) and three on the ticket branch (`83a14cd23`, with
the diagnostic output below, a few lines per long task), on 2027-01-02 in the agent's container. Not a quiet machine: 2
CPUs shared with builds and the automated tests of the same session. `main 2` overlapped a build, `#1649 2` and `#1649 3`
overlapped the builds of the diagnostic runs (wikipedia timed out in `#1649 3`, heise in `#1649 2`), so the absolute
figures are higher than in #1624 and spread widely; the split into tasks does not depend on the load. Per run: style and
layout ms over the page's lifetime, restyled elements, full recalcs, and the four longest tasks (ms, with their style and
layout ms and restyled elements).

| Site | Run | Status | Style ms | Layout ms | Restyled | Full recalcs | Longest tasks |
|---|---|---|---:|---:|---:|---|---|
| wikipedia | main 1 | loaded | 3804.8 | 6353.1 | 68392 | Initial 1, StyleSheets 1 | 11818 (style 1936, layout 2942, 13677); 2558 (style 495, layout 1837, 13677); 1849 (style 0, layout 0, 0); 1734 (style 358, layout 552, 13683) |
| wikipedia | main 2 | timedOut | 7605.7 | 11469.4 | 41033 | Initial 1 | 21905 (style 5079, layout 4717, 13677); 6076 (style 1132, layout 4663, 13677); 3916 (style 1395, layout 2089, 13679); 848 (style 0, layout 0, 0) |
| wikipedia | main 3 | loaded | 3984.5 | 6306.4 | 68392 | Initial 1, StyleSheets 1 | 12838 (style 2117, layout 2850, 13677); 2327 (style 414, layout 1691, 13677); 1851 (style 381, layout 616, 13683); 1747 (style 0, layout 0, 0) |
| wikipedia | #1649 1 | loaded | 3780.7 | 6342 | 68388 | Initial 1, Insertion 1 | 6509 (style 555, layout 2760, 13679); 4812 (style 1869, layout 0, 13677); 2327 (style 601, layout 1590, 13676); 2090 (style 517, layout 1385, 13677) |
| wikipedia | #1649 2 | loaded | 3460.3 | 6382.8 | 68388 | Initial 1, Insertion 1 | 6386 (style 643, layout 2721, 13679); 4550 (style 1656, layout 0, 13677); 2396 (style 495, layout 1765, 13676); 2126 (style 484, layout 1438, 13677) |
| wikipedia | #1649 3 | timedOut | - | - | - | - |  |
| github | main 1 | timedOut | - | - | - | - |  |
| github | main 2 | timedOut | - | - | - | - |  |
| github | main 3 | timedOut | - | - | - | - |  |
| github | #1649 1 | timedOut | 4264.7 | 2174.2 | 10240 | Initial 1, StyleSheets 1, Attribute 1 | 10914 (style 0, layout 0, 0); 6015 (style 0, layout 0, 0); 4029 (style 1860, layout 1601, 3468); 3056 (style 1951, layout 0, 3383) |
| github | #1649 2 | timedOut | 2518.4 | 4181 | 6851 | Initial 1, Attribute 1 | 14077 (style 906, layout 3797, 3468); 6289 (style 0, layout 0, 0); 6001 (style 0, layout 0, 0); 2768 (style 1603, layout 0, 3383) |
| github | #1649 3 | timedOut | 12435 | 2670.7 | 6845 | Initial 1, Attribute 1 | 15558 (style 9076, layout 0, 3383); 6423 (style 0, layout 0, 0); 6222 (style 3344, layout 2391, 3462); 1286 (style 0, layout 0, 0) |
| heise | main 1 | timedOut | 6300.4 | 4453.6 | 9262 | Initial 2, Insertion 1 | 12470 (style 6188, layout 2021, 9206); 6988 (style 0, layout 0, 0); 5368 (style 0, layout 0, 0); 1538 (style 11, layout 1224, 0) |
| heise | main 2 | timedOut | 8616.4 | 5830.8 | 9200 | Initial 2, Insertion 1 | 21434 (style 8579, layout 4692, 9200); 4513 (style 0, layout 0, 0); 3180 (style 0, layout 0, 0); 962 (style 8, layout 855, 0) |
| heise | main 3 | loaded | 5885.8 | 5339.6 | 9222 | Initial 2, Insertion 1 | 11909 (style 5766, layout 2596, 9166); 5518 (style 0, layout 0, 0); 3602 (style 0, layout 0, 0); 1965 (style 48, layout 1725, 56) |
| heise | #1649 1 | loaded | 4578.6 | 1837.6 | 22522 | Initial 2, Insertion 2, Attribute 1 | 3366 (style 2194, layout 0, 4612); 2605 (style 0, layout 0, 0); 2574 (style 1150, layout 918, 4608); 1746 (style 0, layout 0, 0) |
| heise | #1649 2 | timedOut | 9511 | 2835.2 | 9248 | Initial 2, Insertion 1 | 10914 (style 6927, layout 0, 4626); 6975 (style 0, layout 0, 0); 5573 (style 2475, layout 1894, 4622); 4806 (style 0, layout 0, 0) |
| heise | #1649 3 | loaded | 6038.5 | 3801.3 | 17972 | Initial 2, Insertion 1, Attribute 1 | 5304 (style 1159, layout 1097, 4567); 4743 (style 3180, layout 0, 4626); 4047 (style 0, layout 0, 0); 2450 (style 1058, layout 341, 4086) |

github gave no figures within the default 30 s in any run on `main` (its scripts hit the 5 s script limit twice); the same
line with `--site-seconds 90`, three runs on each side (the longest tasks as ms = script + style + layout + rest):

| Site | Run | Status | Style ms | Layout ms | Restyled | Full recalcs | Longest tasks |
|---|---|---|---:|---:|---:|---|---|
| github | main, 90 s 1 | loaded | 7263.5 | 4549.6 | 9999 | Initial 1, Attribute 1 | 17953 (style 0, layout 0, 0); 10245 (style 4042, layout 3283, 3462); 6095 (style 0, layout 0, 0); 3358 (style 2838, layout 315, 3385) |
| github | main, 90 s 2 | loaded | 2774.2 | 2847.4 | 6851 | Initial 1, Attribute 1 | 8011 (style 0, layout 0, 0); 6698 (style 0, layout 0, 0); 6277 (style 2393, layout 1935, 3462); 6256 (style 311, layout 187, 3389) |
| github | main, 90 s 3 | loaded | 4615.9 | 2777.2 | 10240 | Initial 1, StyleSheets 1, Attribute 1 | 11896 (style 0, layout 0, 0); 6521 (style 2338, layout 2152, 3462); 5814 (style 0, layout 0, 0); 2174 (style 1841, layout 139, 3389) |
| github | #1649, 90 s 1 | loaded | 5010.1 | 3034.1 | 6613 | Initial 1 | 13188 (style 776, layout 2184, 3230); 8983 (style 0, layout 0, 0); 5529 (style 0, layout 0, 0); 5367 (style 4095, layout 0, 3383) |
| github | #1649, 90 s 2 | loaded | 3069.5 | 2396.7 | 6617 | Initial 1 | 8273 (style 535, layout 1704, 3234); 7753 (style 0, layout 0, 0); 6192 (style 0, layout 0, 0); 3904 (style 2453, layout 0, 3383) |
| github | #1649, 90 s 3 | loaded | 4158.9 | 4100.1 | 13966 | Initial 1, Insertion 1, Attribute 1 | 8493 (style 429, layout 2008, 3468); 7270 (style 0, layout 0, 0); 5709 (style 0, layout 0, 0); 5635 (style 0, layout 0, 0) |

- **wikipedia**: the first task of 11.8–21.9 s (style 1.9–5.1 s and layout 2.9–4.7 s in one task) is now two: the style
  task (4.6–4.8 s: style 1.7–1.9 s, script 50 ms) and the first layout task (6.4–6.5 s: layout 2.7–2.8 s, style 0.6 s for
  the root's class, cause 1 below). The longest task drops from 11.8–21.9 s to 6.4–6.5 s; still over 1 s, the goal of the
  ticket is not reached. What the rest of both tasks is (about 2.9 s and 3.2 s beyond script, style and layout) was not
  measured: the engine's figures split a task into script, style and layout only. The paint of the first frame of a page of
  13677 elements in the layout task, and `InstallDocument`'s other work (the image URLs, the iframes) and the realm of the
  first script in the style task are likely parts, not proven.
- **heise**: the longest task drops from 11.9–21.4 s (style 5.8–8.6 s with three full recalculations in one task) to
  3.4–5.3 s in the quieter run and 10.9 s in the disturbed one; its first style (2.2–6.9 s) and its first layout are separate
  tasks.
- **github** (90 s): on `main` style and layout of the first rendering are one task of 6.3–10.2 s (style 2.3–4.0 s,
  layout 1.9–3.3 s); on the branch the style is a task of its own (3.9–5.4 s, style 2.5–4.1 s). The first layout (1.7–2.2 s)
  now shows in a script task of 8.3–13.2 s (script 5.1–9.4 s): consistent with a script of the page reading layout before
  the queued task ran (a forced layout counts in the task that asks for it), not proven. github's longest tasks are script
  on both sides (8.0–18.0 s on `main`, 8.3–13.2 s on the branch).

### The further recalculations of wikipedia, with their causes

Found with a local diagnostic build (not committed): the branch with output on stderr for every attribute change of an
element down to depth 4, every subtree mark (`MarkSubtreeStyleDirty`) down to depth 4 with its caller, every sheet change of
the document with its position, every style update of more than 3000 elements, and, in the style engine, why an element
down to depth 4 restyled its subtree (flags, invalidation, changed style). One run of the wikipedia line, the log in the
order of events (times in seconds after the first style):

| s | Log | Restyle that follows |
|---:|---|---|
| 0.0 | the Initial style, 13691 elements | — |
| 2.6 | `attr <html> class: client-nojs → client-js`, in the style task (the head's first inline script) | at once: `subtree restyle <html>: invalidation Self, Subtree`, a style a script forced in the same task (getComputedStyle; `Page.UpdateStyleNow` reports no restyled elements, so the figures do not show it) |
| 5.3 | `subtree dirty <script depth=3> Insertion`, three times: ResourceLoader appends its scripts to `<head>` | 5.4: `subtree restyle <head>: flags ChildListStyleDirty, invalidation Self, Subtree, Siblings`; 6.0: 13693 elements, no full recalculation, in the first layout task |
| 14.8, 20.0 | no insertion and no attribute change down to depth 4: `subtree restyle <head>: flags ChildListStyleDirty, invalidation Self, Subtree, Siblings` again, the element count falls by one each time (ResourceLoader removes its loaded scripts from the head; a removal marks only the parent) | 15.6: 13691 and 20.8: 13690 elements, no full recalculation |
| 28.3 | `sheets of the document: 13 -> 14, full restyle: a sheet was inserted before others; new sheets at: 2` | 28.8: 13697 elements, the `StyleSheets` full recalculation |
| 30.9 | `attr <html> class`: `vector-sticky-header-enabled` removed (after `vector-animations-ready` added) | 32.0: 13710 elements, the `Attribute` full recalculation (font family and scroll padding of the root change) |

1. **The root's class, client-nojs to client-js**: the first inline script of the head
   (`document.documentElement.className = "client-js vector-feature-…"`, the markup has `<html class="client-nojs …">`)
   changes the class of the root. The engine parses the whole document and styles it (`InstallDocument`, for the background
   images) before it runs the parser-blocking scripts (Q13); a browser runs this script before the body exists, so its first
   style already sees `client-js`. The root's class restyles its subtree, the whole page; on the branch a script forces that
   style in the style task, so it is in no restyle count.
2. **Scripts appended to and removed from the head**: ResourceLoader (`mw.loader`) appends `<script>` elements to `<head>`
   and removes them once they ran. The page's sheets have `:empty` without a type selector (`.thumbcaption:empty{…}`), so
   every element depends on its children (`RuleSet.DependsOnChildren`: `_childListAnyTag`), the head too; a changed child
   list of the head invalidates the head, its subtree and, as the sheets have sibling combinators, its following siblings:
   the body with the whole page. The head has children before and after, its `:empty` never changes, so these restyles are
   wasted. These are the recalculations without a full recalculation: the insertion (6.0 s) and the two removals (15.6 s,
   20.8 s).
3. **A style sheet inserted in the middle of the order** (the `StyleSheets` full recalculation): ResourceLoader inserts the
   style elements of the modules it loads before `<meta name="ResourceLoaderDynamicStyles">`, which stands in front of the
   three linked `load.php?…only=styles` sheets (the log: the new sheet at position 2 of 14). The sheet change of #1616
   (`AngleSharpStyleEngine.ApplySheetChange`) extends the rule set only for sheets appended after the others; a sheet before
   others restyles the whole document.

#1624's "twice without a full recalculation, once full for a sheet" after the first task are 2 and 3; which two of the
three head changes its runs kept among their longest tasks depends on the run (the figures keep five per page). The later
`Attribute` recalculation (Vector's sticky header class) is a fourth kind, and 1 a whole-page restyle that no count shows.
Fixes as follow-ups: run the head's parser-blocking scripts before the first style (1), a child-list invalidation for
`:empty` that restyles only where the emptiness of the element changed (2), an inserted sheet's rules applied with their
order without a full restyle (3).
