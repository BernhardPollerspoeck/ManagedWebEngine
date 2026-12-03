# CLAUDE.md

Rules for developers and agents working in this repository. The full plan is in `browser-engine-plan.md`; where this file and the plan differ, ask instead of deciding.

## What this repo is

ManagedWebEngine is an embeddable browser engine in managed .NET, delivered as an SDK (NuGet packages). It is not a finished browser. Target systems are Windows and Linux, no Mac. License: MIT.

## Stack

- .NET 11 (`net11.0`), C#.
- xUnit v3 for all test projects.
- SkiaSharp (paint backend, image decoding) with native assets for Linux (`NoDependencies`) and Windows; its version follows the Avalonia version of the demo host (see `Directory.Packages.props`).

## Layout

```
ManagedWebEngine.slnx                 the one solution file in the repo root
global.json                           pins the .NET 11 SDK and the Microsoft.Testing.Platform test runner
Directory.Build.props                 net11.0, nullable, implicit usings, warnings as errors, MIT package metadata
Directory.Packages.props              central package management: every package version lives here, projects name no versions
src/Core/ManagedWebEngine.Dom         own DOM (namespace ManagedWebEngine.Dom) and the shared primitives (ManagedWebEngine.Primitives)
src/Core/ManagedWebEngine.Core        pipeline, event loop and wiring; references only Dom and the Abstractions
src/<Area>/ManagedWebEngine.<Module>.Abstractions   the contract of a module (Net, Html, Css, Text, Images, Paint, Layout, Host)
src/<Area>/ManagedWebEngine.<Module>.<Implementation>   one or more implementations (Images.Skia, Paint.Skia, ...)
src/Net/ManagedWebEngine.Net.HttpClient   IHttpTransport on the runtime's HttpClient (http and https only, no redirects followed)
src/Net/ManagedWebEngine.Net.Cookies      ICookieStore: in-memory cookie jar (RFC 6265bis) with a small built-in public suffix list
src/Net/ManagedWebEngine.Net.Cache    IHttpCache in memory: size-limited LRU, shared by an engine's pages (RFC 9111 subset)
src/Rendering/ManagedWebEngine.Images.Svg     IVectorImageDecoder: SVG images with Svg.Skia, rasterised at the drawn size (Core's image cache asks per frame)
src/Rendering/ManagedWebEngine.Text.HarfBuzz   IFontSystem and ITextShaper: HarfBuzzSharp shaping, Skia font discovery, embedded Noto fonts (Fonts/, SIL OFL; Noto Sans Hebrew and Arabic for fallback), page web fonts (CSS font matching, unicode-range, WOFF 1.0)
src/Rendering/ManagedWebEngine.Text.Unicode    ILineBreaker: own UAX #14 line break opportunities; IBidiResolver: own UAX #9 bidi levels (BidiData.Generated.cs from the Unicode data files)
src/Script/ManagedWebEngine.Script.Abstractions   the script contract: IScriptEngine (a realm per document), IScriptRealm (evaluate a classic script with URL and line offset, evaluate a module script with its import graph, invoke callbacks, DefineGlobal for the later bindings), ScriptError, ScriptLimits, IScriptHost (console, timers, microtasks, module resolution and module fetch by URL, selector matching, HTML fragment parsing and serialization for innerHTML, style declaration parsing for element.style; implemented by Core)
src/Script/ManagedWebEngine.Script.Jint   IScriptEngine on Jint (BSD-2-Clause): console, globalThis/window/self, timers, queueMicrotask, read-only location.href; ES modules on Jint's module loader (resolution and fetch through the host, Jint's module cache per realm as the module map); the DOM bindings in Bindings/ (innerHTML, outerHTML, insertAdjacentHTML/Element/Text, element.style as CSSStyleDeclaration over the style attribute, dataset), with events (EventTarget, the event interfaces, on* handlers and attributes; Core fires them from input and loading, contracts.md 9.31); the window and layout APIs (getComputedStyle, element geometry, scrolling, requestAnimationFrame, matchMedia, navigator, location and history; navigations and history entries go to the host as messages, contracts.md 9.35); Jint's time, statement, memory and recursion limits
src/Tooling/ManagedWebEngine.Cdp      minimal Chrome DevTools Protocol server (Kestrel from the ASP.NET Core shared framework): HTTP endpoints, WebSocket sessions and domains on top of IEngineConnection, references only Host.Abstractions
src/Hosts/ManagedWebEngine.Host.Headless   headless host: HeadlessRenderer (page to PNG, own PNG encoder), the console commands "render" and "serve" (CDP); HeadlessEngine.cs is its composition root, the only place that names implementations
src/Hosts/ManagedWebEngine.Host.Avalonia   the NuGet Avalonia control WebView (for Vandle): page surface, scrollbar, navigation, back/forward history, events, zoom, screen readers (automation peers from the engine's accessibility tree, a focus proxy so the page's focus moves are announced); references only Host.Abstractions and Avalonia, the host passes an IEngineConnection; README.md is the package's readme
src/Hosts/ManagedWebEngine.Host.Avalonia.DevTools   the NuGet Avalonia control DevToolsView (F12 inspector, for Vandle as a tab): DOM tree, highlight of the hovered element, matched rules, box model and computed style of the selected element, "Select element" mode; talks only through the host messages (the host passes the page's messages to HandleMessage, e.g. from WebView.EngineMessageReceived); references only Host.Abstractions and Avalonia; README.md is the package's readme
src/Hosts/ManagedWebEngine.Host.Demo   the demo window (Avalonia desktop app) on WebView: address bar, back/forward/reload, Ctrl+Plus/Minus/0 zoom, F12 docks the inspector (DevToolsView) below the page; DemoEngine.cs is its composition root
src/Hosts/ManagedWebEngine.Host.Web   the test browser as a web host (Kestrel from the ASP.NET Core shared framework): a static client page (wwwroot/, embedded) drives one engine page per WebSocket; frames as PNG, input, history, console, timings, source, viewport and screenshots; it uses the headless host's composition root, PNG encoder and full-page renderer, and the demo's AddressNormalizer.cs and StartPage.html as linked files
src/Process/ManagedWebEngine.Ipc     the process boundary (references only Host.Abstractions and Net.Abstractions, no package): the host messages as length-prefixed JSON (System.Text.Json with source generation, a "$type" property per message, Q10) over a named pipe (Windows) or a Unix domain socket (Linux), frames in shared memory (memory-mapped slot files in a session folder, in /dev/shm on Linux), IpcEngineConnection (the host's IEngineConnection to an engine in its own process, optional heartbeat and memory limit), RendererProcessManager (an IEngineConnection with a renderer process per page, all sharing one network process: PageCrashed when one dies or misses its heartbeat, Reload restarts it; see contracts.md 9.33) and IpcEngineServer (the renderer's side); the network process's side too: NetworkServer (serves one IHttpTransport, ICookieStore and IHttpCache to every renderer that connects, binary messages with request ids, response bodies in 64 KiB chunks), NetworkClient (the renderer's proxies of the three contracts; pending requests fail with ConnectionReset, so the page sees ConnectionFailed, when the network process dies, and the next call connects again) and NetworkProcess (the host's keeper of one network process per engine: started next to the renderer, started again on the same endpoint when it dies)
src/Process/ManagedWebEngine.Renderer   the renderer program: the engine in its own process, built like the headless host's engine (RendererEngine.cs is its composition root) but without network implementations (its network is the NetworkClient to the engine's network process, `--network <endpoint>`), serving one connection; started by IpcEngineConnection, never by people. Hosts that reference it get it (with its own executable) copied next to them; IpcEngineConnection starts that executable when the renderer is self-contained or the host does not run on the dotnet host (then with DOTNET_ROOT of the host's runtime), else the .dll on the host's dotnet
src/Process/ManagedWebEngine.Sandbox.Abstractions   the process sandbox contract (no reference, no package): IProcessSandbox starts a renderer confined, with only the handles and folders it is given (SandboxStartInfo); RendererProcessOptions.Sandbox passes one to IpcEngineConnection and RendererProcessManager (null: no sandbox, for debugging)
src/Process/ManagedWebEngine.Sandbox.Windows   AppContainerSandbox (P/Invoke, no package): the renderer in an AppContainer without capabilities (low integrity, no network, no user files) and a job object (no child processes, UI restrictions, memory limit, ended with the job); its pipe to the host is an inherited handle, its program and runtime folders and its session folder get ACL entries, the network process's pipe grants its SID; what it allows and why: contracts.md 9.35
src/Process/ManagedWebEngine.Network   the network program: the engine's HTTP transport, cookie jar and HTTP cache in their own process (Program.cs is its composition root), serving every renderer of an engine; started by NetworkProcess (IpcEngineConnection starts one per connection unless the host passes a shared one), never by people; prints "listening" when ready and ends when its standard input closes. Hosts that reference it get it copied next to them, like the renderer
src/Tooling/ManagedWebEngine.Mcp   the MCP server for agents (stdio): one page driven through the host messages, history kept by the server; it uses the headless host's composition root
src/Accessibility/ManagedWebEngine.Accessibility   the accessibility tree (roles from HTML-AAM and ARIA, accname 1.2 names, states, bounds from the fragments); a library Core uses, no contract of its own
src/Rendering/ManagedWebEngine.Layout   own layout: box tree builder, dispatcher (atoms), Block/, Inline/, Flex/, Table/ and Grid/ formatting contexts, Positioned/ (absolute and fixed boxes, and the sticky offset the paint phase and hit testing apply without relayout); its Paint folder holds the paint phase (fragments to display list)
tests/ManagedWebEngine.Dom.Tests      unit tests of the DOM
tests/ManagedWebEngine.Core.Tests     unit tests of Core
tests/ManagedWebEngine.Net.HttpClient.Tests   unit tests of the HttpClient transport (test handler, no network)
tests/ManagedWebEngine.Net.Cookies.Tests   unit tests of the cookie jar (Set-Cookie parsing, cookie dates, eviction, suffix list)
tests/ManagedWebEngine.Contracts.Tests   contract tests, public-surface, message and dependency-rule tests (the HTTP transport, cookie and cache suites also run through the network process's IPC proxies, Net/NetworkProxyContracts.cs)
tests/ManagedWebEngine.<Module>.<Implementation>.Tests   unit tests of an implementation (Text.HarfBuzz, Text.Unicode)
tests/ManagedWebEngine.Paint.Skia.Tests  unit tests of the Skia paint backend: display lists rendered to PNG, pixels compared
tests/ManagedWebEngine.Host.Headless.Tests   PNG encoder tests and the end-to-end tests (local HTTP server and files rendered to PNG, pixels checked); OutOfProcessEndToEndTests runs every end-to-end test again with the engine in the renderer process, OutOfProcessTests checks frames through shared memory and that a killed renderer gives every page an EngineFault; EventScreenshotTests clicks and types on `tests/reference-pages/events/interactive.html` (the interactive events page testers open in the test browser or demo) and writes `screenshots/events/interactive-after-input.png`; RendererProcessManagerTests checks the process per page (two pages in two processes, a killed one crashes alone with PageCrashed, Reload recovers it, a hung renderer via the `--test-hooks` hook is detected, the memory limit on Linux); WindowsSandboxTests (Windows CI only, left out by name on Linux) renders a page in the AppContainer sandbox and proves from inside with the `--test-hooks` probe that a user file, a process and a socket all fail and a system font is readable; NetworkProcessTests checks that two renderers share a cookie through one network process and that a killed network process fails the pending navigation with ConnectionFailed and is started again
tests/ManagedWebEngine.Cdp.Tests     the CDP server with the real engine against a ClientWebSocket client on a free port, and the serve command as a process (stopped by Browser.close, SIGINT and SIGTERM)
tests/ManagedWebEngine.Host.Avalonia.Tests   unit tests of WebView (history, events, link handling, zoom, the automation peers that mirror the accessibility tree, the focus proxy and the input through it) in a headless window against the scripted engine connection
tests/ManagedWebEngine.Host.Avalonia.DevTools.Tests   unit tests of DevToolsView (tree expand, selection, style pane, highlight and inspect messages) in a headless window against the scripted engine connection
tests/ManagedWebEngine.Host.Demo.Tests   unit tests of the demo window's logic (address normalisation, window title, zoom steps) and the window screenshots `screenshots/demo/start-page.png`, `start-page-zoom-150.png`, `selection.png`, `inspector.png` (F12 open, the heading selected and highlighted) and `crashed.png` (out of process, the renderer killed: the web view's crash page with Reload; the test then reloads) on Avalonia's headless platform; no real window opens
tests/ManagedWebEngine.Host.Web.Tests   the web host in process on a free port with the real engine against a ClientWebSocket client (local pages in Pages/), its command line as a process (SIGINT, SIGTERM, wrong arguments), and the frame screenshots `screenshots/web-host/reference-page.png` and `reference-page-phone.png`
tests/ManagedWebEngine.Mcp.Tests      the MCP tools called through an in-process MCP client and server over pipes, against the local pages in Pages/
tests/ManagedWebEngine.Accessibility.Tests   role mapping, accname fixtures (the spec's examples) and tree tests on parsed HTML without layout
tests/ManagedWebEngine.Layout.Tests   geometry tests of the layout with hand-styled DOMs and the fixed-advance font
tests/reference-pages/<feature>/     self-written HTML reference pages with their own images (basics, block-inline, ...), rendered by the autotest render step; next to each <page>.html its committed reference image <page>.png
tests/ManagedWebEngine.TestDoubles    shared test doubles of the contracts (a library, not a test project)
tests/ManagedWebEngine.Html.AngleSharp.Tests   unit tests of the AngleSharp HTML parser (encoding sniffing, conversion)
tests/ManagedWebEngine.Conformance.Html5Lib   html5lib tree-construction runner (a console program) and its baseline.txt
tests/ManagedWebEngine.Benchmarks     BenchmarkDotNet suite of the pipeline phases (a console program, not part of the autotest run)
tests/data/html5lib-tests             vendored html5lib tree-construction .dat files with LICENSE and upstream commit (README)
tests/ManagedWebEngine.Conformance.Wpt   WPT reftest runner (a console program) and its baseline.txt; also runs the testharness.js pages (--testharness, baseline-testharness.txt and baseline-testharness-all.txt) and the Acid2 step (--acid2)
tests/ManagedWebEngine.Conformance.Wpt.Tests   unit tests of the WPT runner (fuzzy parsing, match/mismatch, reference chains, testharness result parsing)
tests/ManagedWebEngine.RenderCompare   comparison of the rendered reference pages with their committed reference images (a console program; reuses the WPT runner's PixelCompare, Fuzzy and ReftestJudge as linked source)
tests/ManagedWebEngine.RenderCompare.Tests   unit tests of the render comparison (identical, within and beyond the tolerance, meta fuzzy, size change, missing reference)
tests/ManagedWebEngine.Conformance.History   conformance history (a console program): the curve of every suite over time from the git history of tests/*/baseline.txt
tests/ManagedWebEngine.Conformance.History.Tests   unit tests of the conformance history (baseline format, CSV, SVG chart, fake git repositories)
tests/data/wpt                        vendored WPT reftests and testharness.js tests, with LICENSE.md and upstream commit and directories (README)
tests/data/acid/acid2                 vendored Acid2 test page, reference page and reference image, with source and licence note (README)
tests/ManagedWebEngine.Conformance.Test262   test262 runner against IScriptEngine (a console program), its baseline.txt and feature skip list
tests/ManagedWebEngine.Conformance.Test262.Tests   unit tests of the test262 runner (frontmatter, negative tests, async, strict modes)
tests/data/test262                    vendored test262 harness/, test/language/ and test/built-ins/ with LICENSE and upstream commit (README)
tests/run-autotest.sh                 the automated test suite (see below)
tests/update-references.sh            re-renders every reference page and overwrites its reference image (see below)
tests/run-benchmarks.sh               the benchmark run (see below)
ci/github-actions                     GitHub Actions workflows ci.yml and nightly.yml, kept outside .github/workflows (see CI below)
THIRD-PARTY-NOTICES.md                the licences of all third-party packages, fonts and vendored test data
docs/architecture/contracts.md        the design of the DOM, the contracts, the dependency graph and the work packages
```

Areas in the plan: Core, Net, Html, Css, Script, WebApi, Rendering, Gpu, Media, Rtc, Security, Process, Accessibility, Tooling, Hosts. Later test projects in the plan: `ManagedWebEngine.Conformance.Wpt`, `ManagedWebEngine.Conformance.Test262`, `ManagedWebEngine.Conformance.Html5Lib`, `ManagedWebEngine.Benchmarks`, `ManagedWebEngine.Render.Tests`.

The project references follow the dependency graph in `docs/architecture/contracts.md` (section 6); `tests/ManagedWebEngine.Contracts.Tests` checks it. Dom and the Abstractions reference no package.

## Commands

Run from the repo root; the .NET 11 SDK is picked by `global.json`.

```
dotnet restore
dotnet build -c Release
dotnet test -c Release
dotnet pack -c Release -o artifacts/packages
```

- Build output: libraries under each project's `bin/`, NuGet packages under `artifacts/packages/`.
- `dotnet test` runs on Microsoft.Testing.Platform (set in `global.json`). One project: `dotnet test --project tests/ManagedWebEngine.Dom.Tests -c Release`. A filter: add `--filter-method "*Attribute*"`.
- The demo window takes `--out-of-process` before its optional URL (`ManagedWebEngine.Host.Demo --out-of-process [url-or-file]`): the engine then runs in the renderer program next to it, one renderer process per page (`RendererProcessManager`), with the system fonts as in-process. A crashed or hung renderer shows the web view's crash page with Reload, which starts a new renderer for the page. On Windows the renderers run in the AppContainer sandbox (contracts.md 9.35); `--no-sandbox` after `--out-of-process` turns it off to debug a renderer. A sandboxed renderer cannot read `file:` pages outside the demo's folder.
- Whoever adds a host adds to this file how it builds and which program starts (and, for a desktop app, its short name of lower-case letters, digits and hyphens). The Avalonia controls for Vandle are `ManagedWebEngine.Host.Avalonia` and the inspector `ManagedWebEngine.Host.Avalonia.DevTools` (libraries, packed by `dotnet pack`; nothing to start).

### Render a page with the headless host

The headless host is a one-off console command (no server, no window). It builds with the solution or on its own:

```
dotnet build src/Hosts/ManagedWebEngine.Host.Headless -c Release
dotnet src/Hosts/ManagedWebEngine.Host.Headless/bin/Release/net11.0/ManagedWebEngine.Host.Headless.dll \
  render <url-or-file> --out <file.png> [--width 1024] [--height 768] [--scale 1] [--full-page] [--console] [--timings] [--animation-time <ms>] [--out-of-process]
# or: dotnet run --project src/Hosts/ManagedWebEngine.Host.Headless -c Release -- render tests/reference-pages/basics/article.html --out article.png
```

- `<url-or-file>`: an `http:`, `https:`, `file:`, `data:` or `about:blank` URL, or the path of a local file.
- `--width`/`--height`: the viewport in CSS px; `--scale`: device pixels per CSS px (the PNG is width × scale by height × scale); `--full-page`: the viewport grows to the document's height (at most 16384 device px) before the PNG is taken.
- `--console`: prints the page's console lines (console calls of its scripts, uncaught script errors, scripts that failed to load or were skipped) to stdout as `[console.<level>] <text> (<source>:<line>)`.
- The page's scripts run (Jint): classic scripts inline and external, blocking in document order after the parse; then the deferred ones in document order, classic `defer` scripts and module scripts (`type=module`, inline or external) without `async`; `async` scripts, classic and module, on arrival. Classic scripts with `nomodule` do not run. Scripts see the DOM and its events; a render takes no input, so of the events only DOMContentLoaded and load fire.
- Module scripts: static `import`/`export`, dynamic `import()` (also from classic scripts) and import maps (`<script type=importmap>`, inline only: `imports` and `scopes`, all maps of the document merged in document order, the first mapping of a specifier wins). Every module URL is fetched and evaluated once per document. Modules are fetched by Core's resource loader (the page's proxy, cookies and cache apply), as UTF-8; a module is keyed by its requested URL and its relative imports resolve against the response URL after a redirect. The fetches a module graph needs run while the engine thread waits, at most the time left of the script time limit (`ScriptLimits.Timeout`) for each; a module that does not arrive in time is a console error like a network error. A resolution, network or syntax error goes to the console with the source URL and line, and the other scripts still run.
- Not supported for modules: CORS and MIME type checks, JSON and CSS modules (import attributes are a TypeError), external import maps. Top-level `await` works as far as Jint 4.6 supports it within one evaluation (for example awaiting a settled promise); a module that awaits something settled only later (a timer, a later task) is not covered and not tested.
- `--out-of-process`: the engine runs in its own process, the renderer program `ManagedWebEngine.Renderer.dll` next to the headless host (started with the same dotnet host, connected over a named pipe on Windows or a Unix domain socket on Linux, frames through shared memory). The PNG is the same as in-process (the renderer gets `--animation-time` and keeps the caret on, as the in-process engine of the headless host does); `--timings` prints nothing then (the timings stay in the renderer). `serve` takes the option too. A renderer that does not start ends either command with its reason and exit code 1. If the renderer dies, the pages get an engine fault (exit code 1), never a hang.
- `--timings`: prints the phase timings of the navigation as one line, in ms: `timings parse=1.2 style=3.4 layout=5.6 paint=0.7 raster=2.1 total=40.3`. Parse is HTML to DOM, style the cascade and computed values, layout the box tree and formatting contexts, paint the paint phase (fragments to display list), raster the Skia backend and reading the pixels; each is summed over every frame up to the written one. Total is the wall time from the start of the navigation to the written frame, so it includes loading and is at least the sum. Core measures them (`RenderTimings`, handed to `EngineServices.Timings`).
- `--animation-time <ms>`: shows every CSS transition and animation of the page that many ms after it started, instead of running them on the clock (`EngineServices.AnimationTime`), so a screenshot of an animated page is reproducible. Without it animations run in real time and the PNG shows the frame right after load. The autotest render step shows the pages of `tests/reference-pages/animations/` at 0, 500 and 1000 ms (`<page>-0.png`, `<page>-50.png`, `<page>-end.png`).
- Exit code 0 on success. On failure (network error, unsupported content type, engine fault, no frame within 60 s) it prints the reason and exits with 1; if the document could not be loaded, the PNG holds the engine's error page. Wrong arguments exit with 2.
- Only the embedded fonts (Noto Sans, Noto Sans Mono, and Noto Sans Hebrew and Noto Sans Arabic as fallback) and the page's own web fonts (`@font-face`, TTF, OTF and WOFF 1.0) are used, so a page renders the same on every machine.

### CDP server in the headless host

`serve` runs the headless host as a Chrome DevTools Protocol server until Ctrl+C (SIGINT), SIGTERM or a client's `Browser.close`; each ends it with exit code 0:

```
dotnet src/Hosts/ManagedWebEngine.Host.Headless/bin/Release/net11.0/ManagedWebEngine.Host.Headless.dll \
  serve --cdp-port <port> [--width 1024] [--height 768]
# or: dotnet run --project src/Hosts/ManagedWebEngine.Host.Headless -c Release -- serve --cdp-port 9222
```

- Like Chrome's debugging server it answers 403 to a Host header that is not an IP address or `localhost` (DNS rebinding) and refuses WebSocket connections that carry an `Origin` header (web pages); CDP clients such as Playwright send none.
- It binds to `127.0.0.1` only and prints `DevTools listening on ws://127.0.0.1:<port>/devtools/browser/<id>`. `--cdp-port 0` picks a free port; `--width`/`--height` are the viewport of new targets in CSS px.
- HTTP: `/json/version`, `/json/list` (also `/json`), `/json/new?<url>` (PUT only, as Chrome since version 111); WebSockets: the browser URL from `/json/version` and `ws://127.0.0.1:<port>/devtools/page/<targetId>` per page.
- Domains: `Browser.getVersion`/`close`; `Target.getTargets`/`createTarget`/`closeTarget`/`attachToTarget` (flatten sessions only)/`setDiscoverTargets`; `Page.enable`/`navigate`/`reload`/`stopLoading`/`getFrameTree`/`captureScreenshot` (png, clip, captureBeyondViewport) with the events `frameNavigated`, `domContentEventFired`, `loadEventFired` and `lifecycleEvent` (init, DOMContentLoaded, load); `Emulation.setDeviceMetricsOverride`; `Input.dispatchMouseEvent`/`dispatchKeyEvent`/`insertText`; `DOM.getDocument` (root only) and `DOM.getOuterHTML` (root); `Runtime.enable`, while `Runtime.evaluate` answers with the error "JavaScript not available yet". Other methods answer with the standard error -32601 "method not found".
- A clicked link is followed by the server (the engine leaves link navigation to the host). Playwright's `connectOverCDP` does not work yet (it needs JavaScript and more domains).
- It needs the ASP.NET Core runtime (`Microsoft.AspNetCore.App`, part of the .NET SDK and of the ASP.NET Core runtime installers).

### MCP server for agents

`src/Tooling/ManagedWebEngine.Mcp` is a console program that speaks MCP over stdio (official MCP C# SDK `ModelContextProtocol`, Apache-2.0 with MIT parts). An agent uses it as its browser: one page per server process, viewport 1024×768 CSS px.

```
dotnet build src/Tooling/ManagedWebEngine.Mcp -c Release
dotnet src/Tooling/ManagedWebEngine.Mcp/bin/Release/net11.0/ManagedWebEngine.Mcp.dll [--system-fonts]
```

- Without options only the embedded fonts are used (like the headless host); `--system-fonts` adds the system fonts with the embedded ones as fallback. Wrong arguments exit with 2.
- stdout carries only the MCP protocol; the server logs nothing.
- Tools: `navigate(url)` (a URL or a local file path), `screenshot(full_page?)` (PNG image content), `read_page()` (title, URL, scroll position, text with `#` headings and `[n]` link markers, list of links), `read_tree(max_depth?)` (title, URL, scroll position and the accessibility tree, one node per line indented by depth: `[ref] role "name"`, then `level=`, `value="…"`, `description="…"` and the states `focusable focused checked mixed selected expanded collapsed disabled required invalid`; nodes deeper than `max_depth` are left out, the document is depth 0; a text node that only repeats its parent's name is left out), `click(link?, ref?, x?, y?)` (link number from `read_page`, a `ref` from `read_tree`, which performs the node's default action, or a point of the viewport in CSS px; a click that submits a form loads its result with the form's method and body), `focus(ref)`, `type(ref?, text)` (focuses the text field `ref` first, without it types into the focused field; the answer shows the field's new value), `scroll(dy)`, `back()`, `forward()`, `reload()`. Every tool waits for load state Complete (and the frame after it) or 30 s, and returns failures (timeouts, failed navigations, no such link, no page yet, an unknown ref, a node that cannot take the focus or is no text field) as tool errors.
- The refs of `read_tree` are the engine's accessibility node ids (`GetAccessibilityTree`, actions by `PerformAccessibilityAction`): valid until the next navigation (also back, forward, reload and a click that opens a link); after it every old ref is a tool error until `read_tree` is called again. There is no `select_option` yet: the engine cannot operate a `select` (choose an option) so far.
- The engine never navigates on its own: a click on a link is reported by the engine, and the server navigates and keeps the history.

Register it with an MCP client, for example Claude Code (use the absolute path of the built dll):

```
claude mcp add managedwebengine -- dotnet /path/to/repo/src/Tooling/ManagedWebEngine.Mcp/bin/Release/net11.0/ManagedWebEngine.Mcp.dll
```

or in a client's JSON configuration (`.mcp.json`, `claude_desktop_config.json`):

```json
{
  "mcpServers": {
    "managedwebengine": {
      "command": "dotnet",
      "args": ["/path/to/repo/src/Tooling/ManagedWebEngine.Mcp/bin/Release/net11.0/ManagedWebEngine.Mcp.dll"]
    }
  }
}
```

### Testbrowser (web host)

`src/Hosts/ManagedWebEngine.Host.Web` is a small browser around the engine that a person uses in their own browser: the server renders the page with ManagedWebEngine and the browser shows the frames. It is the test browser of test instances and of the Linux bundle (the demo window stays the desktop app for Windows).

- Build: `dotnet publish src/Hosts/ManagedWebEngine.Host.Web -c Release -o artifacts/web` (works in the Linux agent container)
- Output folder: `artifacts/web` (only built files: the managed assemblies, the native SkiaSharp and HarfBuzz libraries under `runtimes/`, and `StartPage.html`; the client page is embedded in the assembly)
- Program that starts: `dotnet ManagedWebEngine.Host.Web.dll --bind 0.0.0.0 --port 5080` (in a test instance) or the published executable `ManagedWebEngine.Host.Web --bind 0.0.0.0 --port 5080`; for developers also `dotnet run --project src/Hosts/ManagedWebEngine.Host.Web -c Release`
- Port: 5080 (HTTP; the client page at `/`, its WebSocket at `/ws`)
- Options: `[--port 5080] [--bind 127.0.0.1] [--system-fonts]`. It binds to `127.0.0.1` by default; `--bind 0.0.0.0` is the way for a test instance. `--port 0` picks a free port. Without `--system-fonts` only the embedded fonts are used (like the headless host); with it the system fonts are added. It prints `Testbrowser listening on http://<address>:<port>/`. Ctrl+C or SIGTERM end it with exit code 0; wrong arguments exit with 2.
- It needs the ASP.NET Core runtime (`Microsoft.AspNetCore.App`, part of the .NET SDK and of the ASP.NET Core runtime installers).
- **Test instances and local use only:** it fetches any URL the person types from the server (also `file:` paths on the server) and has no login. Never expose it publicly.
- Every browser tab (WebSocket) gets its own page on one shared engine, closed with the socket. The toolbar has back, forward, reload/stop and the address field (normalised like the demo: no scheme gets `https://`, a path becomes a `file:` URL on the server); a new tab opens the demo's start page. Ctrl+Plus/Minus/0 zoom (25 to 500 %, as the device scale sent to the engine). The drawer has the panels Console (cleared on each navigation, error counter), Timings (one row per navigation, the running one live), Source (the DOM as the engine serialises it), Viewport (Window, Phone 390×844, Tablet 820×1180, Desktop 1280×800, Full HD 1920×1080; a fixed size larger than the space scrolls) and Screenshot (Visible: the current frame; Whole page: the current URL rendered anew by `HeadlessRenderer`, full page, at the current viewport width and scale, with the embedded fonts).
- Protocol: JSON text messages both ways; each frame is a `frame` header followed by the PNG as a binary message, and the server acknowledges the frame to the engine only after sending it (backpressure).

### Demo window (desktop app)

The demo window is an Avalonia desktop app (`src/Hosts/ManagedWebEngine.Host.Demo`), Windows and Linux.

- Short name: `mwe-demo`
- Build for Windows (works in the Linux agent container): `dotnet publish src/Hosts/ManagedWebEngine.Host.Demo -c Release -r win-x64 --self-contained -p:EnableWindowsTargeting=true -o artifacts/demo-win-x64`
- Output folder: `artifacts/demo-win-x64` (only built files: the exe, the .NET runtime, the managed assemblies, the native `libSkiaSharp.dll` and `libHarfBuzzSharp.dll`, and `StartPage.html`)
- Program that starts: `ManagedWebEngine.Host.Demo.exe [--out-of-process] [url-or-file]`; with `--out-of-process` the engine runs in `ManagedWebEngine.Renderer.exe`, which the publish puts next to the demo (self-contained too, so no installed .NET is needed). If the renderer program is missing, the demo logs why, shows it in the red bar and runs the engine in its own process; a renderer that crashes or does not start later shows the crash page with Reload.
- On a Linux desktop, for developers: `dotnet run --project src/Hosts/ManagedWebEngine.Host.Demo -c Release -- [url-or-file]` (not tested in CI).
- Without an argument it opens the built-in start page (`StartPage.html` next to the program). Ctrl+Plus, Ctrl+Minus and Ctrl+0 zoom the page (25 to 500 %). F12 docks the inspector below the page (resizable; F12 again closes it): the DOM tree, hovering a node highlights it in the page, selecting one shows its matched CSS rules with source and line, its box model and computed style; "Select element" picks the next clicked element in the page. In the address bar, Enter navigates; an address without a scheme gets `https://`, a local path becomes a `file:` URL. Unexpected errors show in a red bar and are logged to `mwe-demo.log` in the user's local application data folder (`ManagedWebEngine/`); the pages' console lines are logged there too.
- The demo uses the system fonts (with the embedded Noto fonts as fallback), unlike the headless host.

## Automated test suite

`.huaibridge/autotest.json` runs `tests/run-autotest.sh artifacts/autotest`. Run it locally the same way:

```
tests/run-autotest.sh            # results in artifacts/autotest
```

- It builds the solution in Release, runs every test project with a TRX report per project into `artifacts/autotest/trx/`, keeps the console output in `artifacts/autotest/dotnet-test.log` and writes `artifacts/autotest/report.md`: per test project the passed, failed and skipped counts and the names of the failed tests.
- Then it runs the html5lib tree-construction suite (`tests/ManagedWebEngine.Conformance.Html5Lib`) against `IHtmlParser`: per-test results in `artifacts/autotest/html5lib/` (`results.tsv`, `failures.txt`, `per-file.md`) and in `report.md` the line "html5lib tree-construction: N of M passed (x %)" with the change against `tests/ManagedWebEngine.Conformance.Html5Lib/baseline.txt`. Tests marked `#script-on` count as skipped. When a change moves the pass count, update `baseline.txt` to the new count in the same ticket.
- Then it runs the WPT reftests (`tests/ManagedWebEngine.Conformance.Wpt`, data in `tests/data/wpt`): every test and its reference chain rendered by `HeadlessRenderer` (800×600, scale 1, embedded fonts) from a local HTTP server on the vendored folder, compared pixel by pixel with `<meta name=fuzzy>`, `rel=match` and `rel=mismatch`. Per-test results in `artifacts/autotest/wpt/` (`results.tsv`, `per-dir.md`) and in `report.md` the line "WPT reftests: N of M passed (x %)" with the change against `tests/ManagedWebEngine.Conformance.Wpt/baseline.txt` and the per-directory table. A page that renders no frame within 5 s counts as failed (timeout). The reftests come from `css/` and the JavaScript directories `dom/nodes`, `dom/events` and `html/dom`; reftests with scripts in the page or a reference chain run here too (the engine runs their scripts before the frame). The JavaScript tests still left out (the `.any.js`, `.window.js` and `.worker.js` tests of `dom/nodes`, `dom/events` and `html/dom`, which need the WPT server's generated wrapper pages) are listed in `tests/data/wpt/needs-javascript.txt`, and the report counts them. When a change moves the pass count, update `baseline.txt` to the new count in the same ticket. On its own: `dotnet run --project tests/ManagedWebEngine.Conformance.Wpt -c Release -- tests/data/wpt artifacts/wpt tests/ManagedWebEngine.Conformance.Wpt/baseline.txt`.
- Then it runs the WPT testharness.js pages (`tests/ManagedWebEngine.Conformance.Wpt --testharness`, same data): every vendored page that loads `resources/testharness.js` and is no reftest, each in a fresh headless engine at 800×600 from the local HTTP server. The vendored `resources/testharness.js` is upstream's; `resources/testharnessreport.js` is our own (not upstream's): it writes the harness status and every subtest as one console line `wpt-testharness-result {json}`, which the runner reads (`TestharnessResult.cs`). A page without a result line within 10 s counts as one failed subtest (timeout); an uncaught error inside testharness.js itself ends the page as a harness error once it has loaded, with the subtests that finished before (testharnessreport.js also writes each finished subtest at once as `wpt-testharness-subtest {json}`); a page whose harness fails before it reports a subtest counts as one failed subtest. The default run takes only `dom/events/` (162 pages, about 3 minutes on two cores) against `tests/ManagedWebEngine.Conformance.Wpt/baseline-testharness.txt`; with `--wpt-testharness-all` (`tests/run-autotest.sh --test262 --wpt-testharness-all artifacts/autotest`, the nightly workflow) it runs every vendored testharness.js page (2311, too slow for every run) against `baseline-testharness-all.txt`. Per-page results in `artifacts/autotest/wpt-testharness/` (`results.tsv`, `per-dir.md`) and in `report.md` the line "WPT testharness: N of M subtests passed (x %)" with the change against the baseline and the per-directory table. When a change moves the pass count or the number of subtests, update both baselines in the same ticket (format below; the conformance history reads only `baseline.txt`). On its own: `dotnet run --project tests/ManagedWebEngine.Conformance.Wpt -c Release -- --testharness tests/data/wpt artifacts/wpt-testharness tests/ManagedWebEngine.Conformance.Wpt/baseline-testharness.txt dom/events/` (the directory prefixes are optional; without them every page runs).
- Then it runs Acid2 (`tests/ManagedWebEngine.Conformance.Wpt --acid2`, data in `tests/data/acid/acid2`): `test.html#top` and `reference.html` rendered by `HeadlessRenderer` (800×600, scale 1, embedded fonts) from the WPT runner's local HTTP server on the vendored folder (the test's external 404 resource is a local `/404/`, see its README), compared pixel by pixel. Both PNGs go to `artifacts/autotest/screenshots/acid/` (`acid2-test.png`, `acid2-reference.png`, the milestone image), and `report.md` gets the line "Acid2: passed." or "Acid2: failed (N differing pixels)." with both images. On its own: `dotnet run --project tests/ManagedWebEngine.Conformance.Wpt -c Release -- --acid2 tests/data/acid/acid2 artifacts/acid2 artifacts/acid2/screenshots`. Acid1 is not vendored (upstream the WPT visual test `css/CSS2/css1/c5526c-display-000.xht`, without a reference); Acid3 needs JavaScript and comes later.
- With `--test262` (`tests/run-autotest.sh --test262 artifacts/autotest`; the nightly workflow does this, the default run and the review packages do not) it then runs test262 (`tests/ManagedWebEngine.Conformance.Test262`, data in `tests/data/test262`) against `IScriptEngine` (Jint): every test of `test/language` and `test/built-ins` in a fresh realm with a prelude (`$262`, `print` from `ScriptFunction`s), the harness includes and the test, in strict and non-strict mode unless the flags say otherwise; negative tests by `ScriptError.Name`, async tests by `$DONE`, the runner's own `IScriptHost` runs microtasks and timers; limits per script: 10 s, call depth 2000. Module tests run once with `EvaluateModule`, the runner's host resolves their imports (and `import()`) as `file:` URLs next to the test, so the `_FIXTURE` files load. Atomics/agent tests (CanBlock flag or `$262.agent`) and the features on `FeatureSkipList.cs` (what Jint lacks or the contract cannot express) as skipped too, each counted separately. Per-test results in `artifacts/autotest/test262/` (`results.tsv`, `per-dir.md`) and in `report.md` the line "test262: N of M passed (x %)" with the change against `tests/ManagedWebEngine.Conformance.Test262/baseline.txt`, the skip counts, the run time and the per-directory table. When a change moves the pass count or the number of tests, update `baseline.txt` in the same ticket (format below). On its own: `dotnet run --project tests/ManagedWebEngine.Conformance.Test262 -c Release -- tests/data/test262 artifacts/test262 tests/ManagedWebEngine.Conformance.Test262/baseline.txt [built-ins/Array/]` (the optional path prefix runs only that part, without the baseline comparison).
- Exit code 0 means every test passed. A failing test or a failed build makes it non-zero. Failing html5lib, WPT, Acid2 and test262 conformance tests do not change the exit code.
- Then it runs the html5lib tree-construction suite (`tests/ManagedWebEngine.Conformance.Html5Lib`) against `IHtmlParser`: per-test results in `artifacts/autotest/html5lib/` (`results.tsv`, `failures.txt`, `per-file.md`) and in `report.md` the line "html5lib tree-construction: N of M passed (x %)" with the change against `tests/ManagedWebEngine.Conformance.Html5Lib/baseline.txt`. Tests marked `#script-on` count as skipped. When a change moves the pass count or the number of tests, update `baseline.txt` in the same ticket (format below).
- Then it runs the WPT reftests (`tests/ManagedWebEngine.Conformance.Wpt`, data in `tests/data/wpt`): every test and its reference chain rendered by `HeadlessRenderer` (800×600, scale 1, embedded fonts) from a local HTTP server on the vendored folder, compared pixel by pixel with `<meta name=fuzzy>`, `rel=match` and `rel=mismatch`. Per-test results in `artifacts/autotest/wpt/` (`results.tsv`, `per-dir.md`) and in `report.md` the line "WPT reftests: N of M passed (x %)" with the change against `tests/ManagedWebEngine.Conformance.Wpt/baseline.txt` and the per-directory table. A page that renders no frame within 5 s counts as failed (timeout). The reftests come from `css/` and the JavaScript directories `dom/nodes`, `dom/events` and `html/dom`; reftests with scripts in the page or a reference chain run here too (the engine runs their scripts before the frame). The JavaScript tests still left out (the `.any.js`, `.window.js` and `.worker.js` tests of `dom/nodes`, `dom/events` and `html/dom`, which need the WPT server's generated wrapper pages) are listed in `tests/data/wpt/needs-javascript.txt`, and the report counts them. When a change moves the pass count or the number of tests, update `baseline.txt` in the same ticket (format below). On its own: `dotnet run --project tests/ManagedWebEngine.Conformance.Wpt -c Release -- tests/data/wpt artifacts/wpt tests/ManagedWebEngine.Conformance.Wpt/baseline.txt`.
- Then it runs the WPT testharness.js pages (`tests/ManagedWebEngine.Conformance.Wpt --testharness`, same data): every vendored page that loads `resources/testharness.js` and is no reftest, each in a fresh headless engine at 800×600 from the local HTTP server. The vendored `resources/testharness.js` is upstream's; `resources/testharnessreport.js` is our own (not upstream's): it writes the harness status and every subtest as one console line `wpt-testharness-result {json}`, which the runner reads (`TestharnessResult.cs`). A page without a result line within 10 s counts as one failed subtest (timeout); an uncaught error inside testharness.js itself ends the page as a harness error once it has loaded, with the subtests that finished before (testharnessreport.js also writes each finished subtest at once as `wpt-testharness-subtest {json}`); a page whose harness fails before it reports a subtest counts as one failed subtest. The default run takes only `dom/events/` (162 pages, about 3 minutes on two cores) against `tests/ManagedWebEngine.Conformance.Wpt/baseline-testharness.txt`; with `--wpt-testharness-all` (`tests/run-autotest.sh --test262 --wpt-testharness-all artifacts/autotest`, the nightly workflow) it runs every vendored testharness.js page (2311, too slow for every run) against `baseline-testharness-all.txt`. Per-page results in `artifacts/autotest/wpt-testharness/` (`results.tsv`, `per-dir.md`) and in `report.md` the line "WPT testharness: N of M subtests passed (x %)" with the change against the baseline and the per-directory table. When a change moves the pass count or the number of subtests, update both baselines in the same ticket (format below; the conformance history reads only `baseline.txt`). On its own: `dotnet run --project tests/ManagedWebEngine.Conformance.Wpt -c Release -- --testharness tests/data/wpt artifacts/wpt-testharness tests/ManagedWebEngine.Conformance.Wpt/baseline-testharness.txt dom/events/` (the directory prefixes are optional; without them every page runs).
- Baseline format: one line `<passed> of <total>`, the two numbers of the report line "N of M passed" (for example `1704 of 1784`); the runners compare against the passed count. The total is stored next to it so that every commit carries its own percentage: a test set that grows or shrinks later does not change the share of older commits. Baselines from before #1189 hold only the passed count.
- At the end it writes the conformance history (`tests/ManagedWebEngine.Conformance.History`): from the first-parent git history of every `tests/*/baseline.txt` (no network, no secrets) `artifacts/autotest/conformance-history.csv` (`date,commit,suite,passed,total,percent`, date in UTC, one row per commit that changed a baseline) and per suite a self-contained SVG line chart `artifacts/autotest/conformance-history/<suite>.svg` (passed share, y axis always 0 to 100 %, a tooltip per point); `report.md` links the charts in "Conformance history". The suite is the folder name without `ManagedWebEngine.Conformance.` in lower case (`html5lib`, `wpt`, later `test262`). Commits whose baseline has no total are in the CSV without a percentage and are not drawn. In a shallow clone (no history) or outside a git checkout the step writes nothing but says in `report.md` that it was skipped and why; it never changes the exit code. On its own: `dotnet run --project tests/ManagedWebEngine.Conformance.History -c Release -- . artifacts/autotest`.
- Exit code 0 means every test passed. A failing test or a failed build makes it non-zero. Failing html5lib and WPT conformance tests do not change the exit code.
- Every test runs in the agent container (no Docker, no services, no secrets). A test that cannot must be left out by name in the script, and `report.md` must say which one and why.
- Screenshots: render screenshots go to `artifacts/autotest/screenshots/<feature>/` as PNG, one per reference page or state, no near-duplicates. The script passes the folder to the tests in the environment variable `MANAGEDWEBENGINE_SCREENSHOTS` (without it, tests write below their output folder), and `report.md` lists the screenshots written. `tests/ManagedWebEngine.Paint.Skia.Tests` writes hand-built display lists (`screenshots/paint/`).
- Render step: after the tests, the script renders every `tests/reference-pages/<feature>/<page>.html` with the headless host to `artifacts/autotest/screenshots/<feature>/<page>.png` (1024×768, full page; output in `render.log`). `report.md` lists the rendered pages and the pages that failed to render. A page that fails to render does not change the exit code. A new feature folder with HTML pages is picked up without changing the script.
- Render comparison: then `tests/ManagedWebEngine.RenderCompare` compares every rendered page with its committed reference `tests/reference-pages/<feature>/<page>.png` (the WPT runner's pixel comparison: largest channel difference of r, g, b and number of differing pixels). Default tolerance: a channel difference up to 8 on up to 100 pixels; a page sets its own with `<meta name=fuzzy content="maxDifference=A-B;totalPixels=C-D">` as in WPT. A page that differs beyond its tolerance or changes size fails the run (non-zero exit code) and gets a diff image (reference faded to grey, differing pixels red) in `artifacts/autotest/screenshots/diff/<feature>/<page>.png`. A page without a reference is listed as new and does not fail; a page that failed to render is listed and does not fail. `report.md` has the section "Render comparison" (from `artifacts/autotest/render-compare/report-section.md`, log in `render-compare.log`).
- `tests/update-references.sh` builds the headless host in Release, renders every reference page exactly as the render step does and overwrites the reference images. The comparison runs only in the Linux job of CI and in the agent container; the Windows job does not render the reference pages (see `ci/github-actions/ci.yml`).
- Render timings: the render step passes `--timings`, and `report.md` gets a "Render timings" table: per rendered page the parse, style, layout, paint, raster and total ms of its navigation. Each page renders in a fresh process, so the numbers include warm-up (JIT): watch them for jumps between runs, not as absolute speed. The benchmarks (above) measure warm.

### Benchmarks

```
tests/run-benchmarks.sh                              # results in artifacts/benchmarks
tests/run-benchmarks.sh artifacts/benchmarks --filter '*Layout*'   # further arguments go to BenchmarkDotNet
```

- `NetworkBenchmarks` measures a 50 MB download from a local server in process and through the network process (`--filter '*NetworkBenchmarks*'`).
- `tests/ManagedWebEngine.Benchmarks` (BenchmarkDotNet, MIT) measures Parse, Style (full cascade of the page), Layout, PaintAndRaster (display list and Skia raster of the 1024x768 viewport) and FullRender (the headless host, navigation to PNG, full page) on every reference page and on large pages generated in code (10,000 paragraphs, a 2,000-row table, 200 nested blocks, 5,000 rules); no large fixtures in the repo.
- Short job, in process: 1 launch, 3 warm-up and 3 measured iterations of about 100 ms each. The whole suite (115 benchmarks) takes about 5 minutes in the agent container.
- `artifacts/benchmarks/summary.md` holds the Markdown table (mean, error, allocations per benchmark and page); BenchmarkDotNet's own reports are under `bdn/results/`, the console output in `benchmarks.log`.
- Not part of the autotest run; numbers depend on the machine, so compare runs on the same machine only.

## CI

GitHub Actions, without secrets; nothing is published (no NuGet push, no release), results are workflow artifacts.

The workflow files live in `ci/github-actions/`, not in `.github/workflows/`: the token the agents push with may not create or change workflow files on GitHub. The repository owner copies them to `.github/workflows/` by hand (see `ci/github-actions/README.md`); change them in `ci/github-actions/` and let the owner copy them again.

- `ci.yml`, on push to `main` and on pull requests: `linux` runs `tests/run-autotest.sh artifacts/autotest` (the same script as the review packages) and uploads `report.md`, the screenshots and the TRX files; `windows` runs `dotnet build` and `dotnet test` in Release (every test project, checked out with LF line endings); `demo-win-x64` publishes the demo window for win-x64 (the command above) and uploads it. The renderer sandbox tests (`WindowsSandboxTests` in Host.Headless.Tests) run only in the Windows job: `tests/run-autotest.sh` leaves the class out by name (`--filter-not-class`).
- `nightly.yml`, daily at 03:00 UTC and by hand (Run workflow): `tests/run-autotest.sh --test262 --wpt-testharness-all artifacts/autotest`, the automated test suite with its conformance numbers (html5lib, WPT reftests, every WPT testharness.js page, test262) and the conformance history, checked out with full history (`fetch-depth: 0`) for it, all of `artifacts/autotest` uploaded.
- The .NET SDK comes from `global.json`. A test that cannot run on Windows is left out by name in `ci.yml`, with the reason.

## Test rules

- Every ticket that changes behaviour adds or updates unit tests (xUnit v3).
- Every ticket that adds or changes a contract (a `*.Abstractions` project) adds contract tests in `tests/ManagedWebEngine.Contracts.Tests`. They run against every implementation of that contract: one abstract test class per contract, one small derived class per implementation (see `Text/LineBreakerContract.cs`).
- Every ticket that changes what a person sees (rendering, layout, paint, a host's window) adds or updates automated tests with screenshots: rendered PNGs of reference pages, written to `<results>/screenshots/<feature>/`. The HTML test pages live as fixtures next to the tests. A reference page under `tests/reference-pages/<feature>/` is enough: the autotest render step renders it.
- A ticket that changes rendering on purpose runs `tests/update-references.sh`, checks the changed reference images, commits them in the same ticket and names the changed pages (`<feature>/<page>`) in its PR. A new reference page gets its reference image the same way. Never update a reference to hide a change that was not intended, and never widen a page's `<meta name=fuzzy>` to make a run pass.
- The conformance suites (WPT, test262, Acid) do not belong in every ticket. They come in their own tickets and are not part of every test run. Exceptions: html5lib tree-construction (#1124), the WPT reftests (#1165, with scripts since #1178), the WPT testharness.js pages of `dom/events` (#1178) and Acid2 (#1187) run in every autotest run, as numbers that never fail the run; every WPT testharness.js page runs only with `--wpt-testharness-all` (nightly). test262 (#1188) runs only with `tests/run-autotest.sh --test262` and in the nightly workflow.
- Every ticket that changes behaviour runs the automated test suite (above) before it is done.
- Never delete, skip or weaken a test to make a build pass.
- Text tests use only the embedded fonts: `new HarfBuzzFontSystem(useSystemFonts: false)`, so results do not depend on the fonts installed on the machine. Render tests that need other fonts map the generic families to font files with its `genericFamilyFiles` option.

## Architecture rules (from the plan)

- Every module is one abstraction project (the contract) plus one or more implementation projects. The abstraction projects are the boundaries of the work packages: a worker gets a contract and a test suite and does not need to know the whole engine.
- Contracts contain only the engine's own types. No type from a third-party library (AngleSharp, Jint, SkiaSharp, ...) appears in an interface, or the module is no longer swappable. Our own DOM (`ManagedWebEngine.Dom`) is the core; everything else docks onto it.
- Contracts between engine and host are asynchronous and serializable (message-capable), so a process boundary can be added later. This cannot be retrofitted.
- Coarse seams are easy (networking, parser: bytes in and DOM out, paint backend: display list in and pixels out, hosts, media backend). Fine seams are the hard ones, mainly JS to DOM (bindings) and DOM to style/layout. They are called millions of times per page: watch performance there.
- No Chromium as browser or fallback. Skia, ANGLE and Dawn are allowed as building blocks.
- Building blocks only under a permissive licence that is compatible with closed source (MIT, BSD, Apache; MPL-2.0 for libdatachannel; MS-PL for Svg.Custom, the SVG parser under Svg.Skia, approved in #1156). Check the licence in the block's own repo before integrating it, and add a row for every new or updated package to `THIRD-PARTY-NOTICES.md` (name, version, licence, source, copyright); `ThirdPartyNoticesTests` in the contract tests fails without it, and `dotnet pack` puts the file into every package. Do not use SIPSorcery (non-standard additional clause since May 2025).
- The renderer needs dynamic code generation (JS compiled to IL), so no Native AOT for the renderer, and a sandbox has to allow it.
- The engine is a UI-free library with two narrow edges: pixels out (onto a Skia surface), and in: input events, window size, navigation. Everything above that is the host's job.
- First hang ready-made building blocks behind the abstractions, then replace them module by module with our own.

## What not to do

- No start scripts, no manifests and no formats for HuAIBridge or its runner in the repo.
- No test data in the repo except the fixtures of the automated tests.
- Do not change `browser-engine-plan.md` as part of a code ticket.
- External PRs are not accepted for now.
