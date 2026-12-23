# Speedometer 3.1: where TodoMVC-JavaScript-ES5 loses its time in ManagedWebEngine (#1476)

Why the first Speedometer workload, TodoMVC-JavaScript-ES5, runs into the timeout in ManagedWebEngine (Jint), where its time
goes, and which fixes come first. No fix in this ticket; the follow-ups are listed at the end.

**Why Chromium appears here.** Chromium is not part of ManagedWebEngine. It is only the yardstick: the Speedometer program
runs the same workload in Playwright's Chromium on the same machine, at the same time, so a step that is slow or broken in
the engine can be told from one that is slow everywhere.

## How it was measured

Runs of 2026-12-22 in the agent container (2 cores, Linux x64, .NET 11, Release build), with the profiling options this
ticket added to the Speedometer program (CLAUDE.md, "Speedometer 3"):

```
dotnet run --project tests/ManagedWebEngine.Benchmarks.Speedometer -c Release -- tests/data/speedometer <results> \
  --workload TodoMVC-JavaScript-ES5 --workload-seconds 90 --trace --step-log 2
```

- **Run A**, the vendored Speedometer as it is, default script limits (`ScriptLimits.Default`, 5 s per script or callback),
  timeout 90 s.
- **Run B**, the same with an experiment outside the repository: a copy of `tests/data/speedometer` in a temporary folder
  whose TodoMVC page got a five-line polyfill of `Element.prototype.replaceChildren` (finding 1) before its scripts, timeout
  120 s. It shows what comes after the first blocker and how fast the first step really is. The vendored copy is unchanged.
- A third run with `--script-timeout off` was started and stopped: run A and B show no script stopped by a limit (below),
  so switching the limit off cannot change the outcome.

The numbers are those of one run each on a small shared machine; they vary by some ten percent between runs (Chromium's
total was 114 ms in run A and 183 ms in run B). The ratios, not the last digit, are what counts.

## Result: the timeout is not the JavaScript speed

The workload does not time out because Jint is slow, and not because the 5 s limit stops a script. It times out because two
DOM methods are missing, a step throws, and Speedometer's runner then waits for ever:

1. **`ParentNode.replaceChildren()` is missing** (no binding anywhere in `src/Script`). The TodoMVC view renders every
   change with `element.replaceChildren(...parsedDocument.body.childNodes)` (`view.js:94`, after a `DOMParser`). Run A: 101
   `TypeError: Property 'replaceChildren' of object is not a function`, one per render, from the very first one at load.
   No todo item is ever shown, so `Adding100Items` "finishes" quickly (248 ms) but adds nothing to the page.
2. **`HTMLElement.click()` is missing** (only the event name "click" is bound, `EventBinding.cs`). `CompletingAllItems` calls
   `checkbox.click()` through Speedometer's page wrapper (`benchmark-runner.mjs:136`). Run A fails one line earlier
   (`checkboxes[i]` is undefined, as no items exist); run B, with items, fails on `click` itself:
   `TypeError: Property 'click' of object is not a function`.
3. **Then Speedometer hangs.** The step's synchronous part threw, so its mark `CompletingAllItems-sync-end` is never set;
   the measurement callback then throws `SyntaxError: Failed to execute 'measure' on 'Performance': The mark ... does not
   exist`, the promise of the step never settles, and the page sits idle until the timeout (the step log's counters stand
   still from second 6 to 120: script, style and layout time do not grow).

**Limits.** No script was stopped by a limit in either run: the step logs have no console line "The script ran longer than
the time limit and was stopped" (nor the memory or statement messages), and the longest task of the steps was 1.7 s
(`app.js`, the start of the TodoMVC app in run B), well below 5 s. The hypothesis of the ticket is refuted for this workload.
It will matter once the steps run: `Adding100Items-sync` is one callback of 1.4 s now; at 4x the item count or on a slower
machine it would come near the 5 s.

## Time per step, against Chromium

Speedometer's own times (ms) of the step parts; the engine's come from the step log (`step` lines), Chromium's from
`summary.md` of the same run.

| Step part | Engine, run A (as vendored) | Engine, run B (with replaceChildren) | Chromium, run A | Chromium, run B | Factor (run B) |
|---|---:|---:|---:|---:|---:|
| Adding100Items-sync | 247.7 (renders throw) | 1390.0 | 50.6 | 61.0 | 23x |
| Adding100Items-async | 42.1 | 318.9 | 32.7 | 50.0 | 6x |
| CompletingAllItems-sync | throws | throws (click) | 13.4 | 17.5 | – |
| CompletingAllItems-async | – | – | 5.7 | 33.5 | – |
| DeletingAllItems-sync | not reached | not reached | 11.1 | 18.0 | – |
| DeletingAllItems-async | not reached | not reached | 0.8 | 3.8 | – |
| **Total** | timeout | timeout | **114.1** | **183.5** | |

So once the DOM gaps are closed, the first step is the measure of the engine's speed: about 23 times Chromium in its
synchronous part (the scripts: event dispatch, model, template, `DOMParser`, insertion) and about 6 times in its
asynchronous part (style, layout and paint of the 100 new items up to the forced `getBoundingClientRect`).

## Time split (step log, run B)

The page's cumulative counters (`GetPerformanceMetrics`) from the step log, in ms. "Load" is from the start to the
Speedometer page loaded (2.5 s); "workload" is from there to the end of `Adding100Items` (6.0 s): the TodoMVC app's load in
the iframe, `prepare` and `Adding100Items`.

| Counter | Load (0 to 2.5 s) | Workload (2.5 to 6.0 s) | Share of the workload's task time |
|---|---:|---:|---:|
| Script (interpreter and bindings) | 11.9 | 3349.2 | (overlaps task time, see below) |
| Style | 173.8 | 415.0 | 15 % |
| Layout | 142.2 | 336.5 | 12 % |
| Paint (display list) | 40.3 | 24.5 | 1 % |
| Raster | 48.5 | 49.4 | 2 % |
| Task time of the page (all engine-thread work) | 2056.8 | 2832.4 | 100 % |
| Garbage collections gen0/1/2 | 3/2/1 | +21/+5/+1 | GC pause 2.9 % of the process's time |

ScriptMs counts the scripts and callbacks of both documents (the Speedometer page and the TodoMVC iframe), the task time only
the tasks the page worked in; the iframe's script tasks are counted in ScriptMs but partly outside the page's task time, so
the two do not add up. Read together with the long tasks of the step log: in the workload, scripts took about 3.35 s
against 0.84 s of style, layout, paint and raster together, so **about 80 % of the time is script** (interpreter and
bindings), about 18 % style and layout, about 2 % paint and raster. Of the load before the workload, 2.0 s are one long
task "Other" (the Speedometer page's parse, style sheets and first render), and the script start of the TodoMVC app
(`app.js`) is one long task of 1.7 s, with Chromium's whole workload at 0.1 to 0.2 s.

Interpreter against bindings, from the EventPipe trace of run B (sample profiler, inclusive share of the samples of the
engine thread's work; the trace holds every thread of 120 s, mostly idle, so the absolute percentages are tiny and only
their ratios count):

| Path (inclusive) | Share of the active engine-thread samples |
|---|---:|
| Jint interpreter (`JintStatementList.Execute` and below) | about 85 % (0.22 % of all samples) |
| of it: DOM bindings (`DomBindings.Guard`, `ClrFunction.Call`) | about 40 % (0.11 %) |
| of it: `DOMParser` → `IScriptHost.ParseHtmlUnsafe` → AngleSharp `HtmlParser.ParseDocument` | about 25 % (0.06 %) |
| Layout (`RenderingPipeline.LayOut`) | about 35 % (0.09 %) |
| Style (`AngleSharpStyleEngine.UpdateStyles`, `UpdateChildList`) | about 25 % (0.06 %) |
| Jint realm creation (`JintScriptEngine.CreateRealm`, once per document, both documents) | about 55 % (0.14 %) |
| Acornima parse of the scripts (`Parser.ParseTopLevel`) | about 20 % (0.05 %) |

(Shares overlap: layout and style run partly inside script calls, forced by `getBoundingClientRect`.)

The hottest paths, named by method:

- **The interpreter itself**: `JintStatementList.Execute`, `JintExpression.Evaluate/GetValue`, `JintCallExpression`,
  `ScriptFunction.Call`, `JintFunctionDefinition.EvaluateBody`, `ExpressionCache.ArgumentListEvaluation`,
  `JintCallStack.Push`, with `Engine.RunBeforeExecuteStatementChecks` (the statement checks of the limits) on every statement.
- **The DOM bindings**: `DomBindings.Guard`/`GuardCore` around every bound method (`DomBindings+<>c__DisplayClass113_*`, the
  generic `Method` wrapper) and `ClrFunction.Call`.
- **`DOMParser.parseFromString`** per render: a whole AngleSharp HTML document per item (`IScriptHost.ParseHtmlUnsafe`,
  `AngleSharpHtmlParser.ParseDocument`, `HtmlParser.Parse`), then converted into the own DOM.
- **Style**: `AngleSharpStyleEngine.UpdateStyles` → `UpdateChildList` → `UpdateChildren` → `Update`, `StyleComputer.Compute`
  and `StyleComputer.Apply`, `DeclarationMapper.Map`.
- **Layout**: `RenderingPipeline.LayOut` (a full layout per forced `getBoundingClientRect`, 18 layouts and 21 style recalcs
  in the workload).
- **Realm creation**: `JintScriptEngine.CreateRealm` for the iframe's document.

Limit of the trace: the EventPipe sample profiler samples every thread every millisecond, and the run is idle for most of its
120 s after the hang, so the active samples are few (about 0.25 % of all). The method ranking is right in its order, but
the exclusive (self) times of the interpreter's frames come out as 0 in `dotnet-trace report topN`; a trace of a run that
does not hang (after fixes 1 and 2) and a narrower provider set will give exact self times.

## Prioritised fixes

| # | Fix | Module | Expected effect | Needs Script.IL? |
|---|---|---|---|---|
| 1 | `ParentNode.replaceChildren()` on Element, Document and DocumentFragment | Script.Jint bindings (`NodeBinding`/`DomBindings`), Dom | Removes the 101 TypeErrors; the todo items appear; precondition of every later step. Also used by other TodoMVC workloads. | No |
| 2 | `HTMLElement.click()` (synthetic click: `click` event, checkbox/radio toggle with `input` and `change`, activation behaviour) | Script.Jint bindings, Core (activation) | `CompletingAllItems` and `DeletingAllItems` run; the workload passes instead of timing out (expected total about 2 to 3 s against Chromium's 0.1 to 0.2 s, from run B's first step). | No |
| 3 | Speedometer's hang: a step that throws should end the run with an error, not wait for ever | none in the engine; it is Speedometer's runner. In the program: the step log already shows it; optional follow-up: stop the worker when the page reports the `measure` SyntaxError | Saves the 90 to 120 s of timeout per broken workload in the nightly run (20 workloads). | No |
| 4 | `DOMParser.parseFromString` cheaper: parse into the own DOM directly, without a whole AngleSharp document per call | Html.AngleSharp, Script.Jint (`ParseHtmlUnsafe`) | About a quarter of the script time of `Adding100Items` (about 300 ms of 1390 ms). | No |
| 5 | Binding call overhead: `DomBindings.Guard`/`GuardCore` and the closure-based `Method` wrappers, the `JsValue[]` argument arrays of `ClrFunction.Call` | Script.Jint bindings | The bindings are about 40 % of the script time; halving their overhead saves about 15 to 20 % of `Adding100Items-sync`. | Partly: Script.IL can call typed bindings without boxing and argument arrays. |
| 6 | Forced style and layout: incremental style for the changed subtree, no full layout per `getBoundingClientRect` | Css.AngleSharp (`UpdateStyles`), Layout, Core (`RenderingPipeline`) | Most of `Adding100Items-async` (319 ms against Chromium's 50 ms; style and layout are about 18 % of the workload). Epic "Inkrementelles Layout". | No |
| 7 | Realm creation per document cheaper (`JintScriptEngine.CreateRealm`: the bindings' prototypes per realm) | Script.Jint | Part of the 1.7 s start of the TodoMVC app; matters for every workload, which all run in an iframe. | Partly |
| 8 | The interpreter itself: the remaining factor of about 10x in plain script (statement dispatch, `RunBeforeExecuteStatementChecks`, call stack, argument lists) | Script.Jint (Jint 4.11.0) | The largest single share once 1 to 7 are done; Jint can be tuned only a little (its statement checks, the limits' per-statement cost). | **Yes**: compiling to IL (epic "Script.IL löst Jint ab") is the lasting fix for the factor 23 in `Adding100Items-sync`. |

Order of work: 1 and 2 first (small, they make the workload pass and every later measurement possible), then a new trace
of the passing run to confirm 4 to 7 with exact self times, then 4 to 7; 8 belongs to Script.IL.

## The profiling options (this ticket)

- `--workload <name>`: only the named default workload(s).
- `--trace`: the engine's child process runs with an EventPipe trace (`DOTNET_EnableEventPipe`, sample profiler and GC
  events) into `<workload>.nettrace`; the child stops itself at its timeout, so the trace is complete. Read it with
  `dotnet-trace report <file> topN -n 30 [--inclusive]` or convert it for speedscope or PerfView.
- `--script-timeout <seconds>|off`: another script time limit than `ScriptLimits.Default` (5 s).
- `--step-log <seconds>`: `<workload>.steps.tsv`, every N s the page's counters (ScriptMs, StyleMs, LayoutMs, PaintMs,
  RasterMs, TaskMs, recalcs, layouts, frames, GCs, heap) with the current Speedometer step, a line per new long task, per
  finished step part and per console error (scripts stopped by a limit among them).
- `summary.md` gets a table of the step parts with Chromium's times.
