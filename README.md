# ManagedWebEngine
[![CI](https://github.com/BernhardPollerspoeck/ManagedWebEngine/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/BernhardPollerspoeck/ManagedWebEngine/actions/workflows/ci.yml)

**An embeddable web browser engine written in managed .NET: HTML, CSS, JavaScript, layout, rendering and networking as swappable modules behind clean contracts.**

![The demo window with the F12 inspector open: the start page rendered by ManagedWebEngine, the h1 selected in the DOM tree, highlighted in the page, and its matched CSS rules on the right](docs/images/demo-inspector.png)

*The demo window (Avalonia) with the built-in F12 inspector: DOM tree, highlight in the page and matched CSS rules. Screenshot taken by the demo's own test on Avalonia's headless platform.*

ManagedWebEngine is delivered as an SDK (NuGet packages) for embedding into .NET applications. It is not a finished browser.

## Why

- **Managed .NET end to end.** The engine is C# on .NET 11: no Chromium, no C++ core. Native code is limited to well-known building blocks such as Skia and HarfBuzz.
- **Memory-safe by design.** The DOM, style, layout and pipeline are managed code.
- **Swappable modules.** Every module is a contract (`*.Abstractions`) plus one or more implementations. Contracts contain only the engine's own types, so the HTML parser, CSS engine, text shaper, paint backend, network stack or script engine can be replaced one by one.
- **Host-agnostic.** The engine is a UI-free library: pixels out, input, window size and navigation in. Engine and host talk through asynchronous, serializable messages, which is why the engine can also run in its own process.
- **Windows and Linux.** Both are target systems (no macOS).
- **MIT licensed**, with only permissive third-party building blocks.

## Gallery

Every image below was rendered by ManagedWebEngine itself from a reference page of the test suite, with the headless host, the embedded fonts and no manual editing:

```
dotnet src/Hosts/ManagedWebEngine.Host.Headless/bin/Release/net11.0/ManagedWebEngine.Host.Headless.dll \
  render tests/reference-pages/backgrounds/gradient-hero.html --out docs/images/gradients.png \
  --width 1024 --height 100 --scale 2 --full-page
```

(`--full-page` grows the viewport to the document's height, so each image ends where the page ends; the bidi page uses `--width 680`.)

| | |
|---|---|
| ![Linear, radial and conic gradients](docs/images/gradients.png) | ![Box shadows and text shadows](docs/images/shadows.png) |
| **Linear, radial and conic gradients** on backgrounds, with rounded corners (`backgrounds/gradient-hero`) | **Box and text shadows:** soft, hard, spread and inset shadows, glowing text and links (`shadows/cards-button-heading`) |
| ![SVG images](docs/images/svg-images.png) | ![2D transforms](docs/images/transforms.png) |
| **SVG images** as `<img>` and CSS background, rasterised at the size they are drawn (`svg-images/svg-images`) | **2D transforms:** rotate, translate, scale and skew (`transforms/transforms`) |
| ![Mixed-direction Hebrew, Arabic and English text](docs/images/bidi.png) | ![CSS grid with explicit lines, spans and dense auto-placement](docs/images/grid.png) |
| **Bidirectional text:** Hebrew and Arabic shaped with HarfBuzz, own UAX #9 bidi, `dir`, `bdo` and `bdi` (`bidi/mixed`) | **CSS grid:** explicit lines, spans, sparse and dense auto-placement, item alignment (`grid/spanning-items`) |

## What works today

- **HTML:** parsing with AngleSharp into the engine's own DOM (WHATWG names and semantics), encoding sniffing, iframes (`src` and `srcdoc`, nested) in the same process.
- **CSS cascade and values:** user-agent style sheet, author style sheets (inline and external), selectors and the dynamic pseudo-classes (`:hover`, `:focus`, ...), custom properties and `var()`, `calc()`, `min()`, `max()`, `clamp()`, `@media`, `@supports` and `@layer`, presentational hints of legacy HTML.
- **Layout:** block and inline, flexbox, grid, tables (including collapsed borders and spans), floats, absolute and fixed positioning, stacking contexts and `z-index`, sizing keywords, inner scroll containers with scrollbars.
- **Text:** HarfBuzz shaping, font fallback with embedded Noto fonts (Latin, Hebrew, Arabic, Mono), own UAX #14 line breaking and UAX #9 bidi, font variants and features, web fonts via `@font-face` (TTF, OTF, WOFF 1.0), text selection.
- **Images and paint:** PNG, JPEG, GIF and WebP, SVG images, layered backgrounds and `background-clip: text`, linear, radial and conic gradients, box and text shadows, outlines, 2D transforms, all painted with a SkiaSharp backend.
- **Animations:** CSS transitions and `@keyframes` animations.
- **Forms:** form controls are rendered, text fields can be edited (caret, selection, clipboard).
- **Scripting:** Jint runs classic scripts (inline, external, `defer`, `async`) and ES modules (`import`, dynamic `import()`, inline import maps) with time, statement, memory and recursion limits; `console`, timers, `queueMicrotask`; first DOM bindings for `document`, nodes, elements, text and selector queries (`querySelector`, `getElementById`, ...). No events and no Window APIs for scripts yet.
- **Custom elements:** `customElements` (`define`, `get`, `getName`, `whenDefined`, `upgrade`), autonomous custom elements (`class extends HTMLElement`) and customized built-in elements (`extends: 'button'`, `is`, `document.createElement(name, {is})`), upgrades in document order, `connectedCallback`, `disconnectedCallback`, `adoptedCallback` and `attributeChangedCallback` with `observedAttributes`, and the `:defined` pseudo-class. A throwing constructor is reported to the console and leaves the element failed. Not yet: form-associated custom elements (`ElementInternals`), scoped registries and shadow DOM.
- **Networking:** HTTP and HTTPS on the runtime's `HttpClient`, an in-memory cookie jar (RFC 6265bis), an in-memory HTTP cache (RFC 9111 subset), a proxy per page.
- **Accessibility:** an accessibility tree with roles (HTML-AAM, ARIA), accessible names (accname 1.2), states and bounds.
- **Process model:** the engine can run out of process in its own renderer program (named pipe or Unix domain socket, frames in shared memory).
- **Tooling:** a headless host that renders pages to PNG, a minimal Chrome DevTools Protocol (CDP) server, an MCP server so AI agents can use the engine as their browser, and a test browser as a web host.
- **Avalonia controls:** `WebView` (navigation, history, events, zoom) and `DevToolsView` (the F12 inspector), both as NuGet packages, plus a demo desktop app.

## Quick start

You need the .NET 11 SDK (`global.json` picks it). From the repository root:

```bash
dotnet restore
dotnet build -c Release
dotnet test -c Release
```

**Render a page to PNG** with the headless host (a one-off console command, no window):

```bash
dotnet run --project src/Hosts/ManagedWebEngine.Host.Headless -c Release -- \
  render tests/reference-pages/basics/article.html --out article.png
```

Options: `--width`, `--height`, `--scale`, `--full-page`, `--console`, `--timings`, `--out-of-process` and more; see [CLAUDE.md](CLAUDE.md#render-a-page-with-the-headless-host).

**Start the demo window** (Avalonia desktop app, Windows and Linux; F12 opens the inspector):

```bash
dotnet run --project src/Hosts/ManagedWebEngine.Host.Demo -c Release -- [url-or-file]
```

**Run the CDP server** (binds to `127.0.0.1`, ends with Ctrl+C):

```bash
dotnet run --project src/Hosts/ManagedWebEngine.Host.Headless -c Release -- serve --cdp-port 9222
```

**Embed the Avalonia `WebView`** (`ManagedWebEngine.Host.Avalonia`). The control contains no engine: the host creates one and passes its `IEngineConnection`:

```csharp
var view = new WebView { Connection = connection };   // set before the view is shown
view.Navigate("https://example.com/");
view.LinkClicked += (_, e) => { /* e.Handled = true to open e.Url elsewhere */ };
view.ZoomFactor = 1.5;                                // 0.25 to 5
```

More in the package README: [src/Hosts/ManagedWebEngine.Host.Avalonia/README.md](src/Hosts/ManagedWebEngine.Host.Avalonia/README.md).

## Architecture in a nutshell

The engine's own DOM (`ManagedWebEngine.Dom`) is the core. Every other module docks onto it through a contract project (`*.Abstractions`) and has one or more implementations. `ManagedWebEngine.Core` runs the pipeline (parse, style, layout, paint) and references only the contracts; which implementation is used is decided by the host in a small composition root. Hosts talk to the engine only through asynchronous, serializable host messages, in process or across the process boundary.

```mermaid
flowchart LR
    subgraph Contracts["Contracts (*.Abstractions)"]
        direction TB
        Net[Net] ~~~ Html[Html] ~~~ Css[Css] ~~~ Script[Script]
        Text[Text] ~~~ Images[Images] ~~~ Layout[Layout] ~~~ Paint[Paint]
    end
    Dom[(Own DOM)]
    Core[Core: pipeline and event loop]
    Impl["Implementations: HttpClient, Cookies, Cache, AngleSharp, Jint, HarfBuzz, Unicode, Skia, Svg, Layout"]
    HostMsg[[Host messages]]
    Hosts["Hosts: Headless and CDP, Avalonia WebView and DevTools, Demo, Web host, MCP"]

    Contracts --> Dom
    Core --> Contracts
    Impl -. implement .-> Contracts
    Core --> HostMsg
    Hosts --> HostMsg
    HostMsg -. optional .- Renderer[Renderer process over IPC]
```

The full design, the contracts and the dependency graph are in [docs/architecture/contracts.md](docs/architecture/contracts.md).

## Conformance

Snapshot of the committed baselines as of 2026-12-02:

| Suite | Passed |
|---|---|
| [html5lib tree construction](tests/data/html5lib-tests) | **1704 of 1784** (95.5 %) |
| [WPT reftests](tests/data/wpt) (CSS2, backgrounds, flexbox, grid, text decoration, values; without JavaScript) | **2372 of 6728** (35.3 %) |

`tests/run-autotest.sh` runs all suites and writes the numbers to `artifacts/autotest/report.md`. The nightly workflow ([ci/github-actions/nightly.yml](ci/github-actions/nightly.yml), daily once the owner has activated it, see [ci/github-actions/README.md](ci/github-actions/README.md)) runs them with the full git history and adds the conformance history: the passed share of each suite over time, drawn from the history of the baseline files, as `conformance-history.csv` and one SVG chart per suite.

## Roadmap

Not done yet, being worked on:

- DOM events and the rest of the DOM bindings (`addEventListener`, `innerHTML`, `element.style`, ...)
- Window APIs for scripts
- `fetch` and `XMLHttpRequest`
- Playwright via CDP (`connectOverCDP`)
- Security: same-origin policy, CORS, CSP
- Web APIs: storage, workers, WebSockets
- Graphics: canvas, WebGL, WebGPU
- Media and DRM
- Sandboxing of the renderer process

## Contributing

Build, test and architecture rules are in [CLAUDE.md](CLAUDE.md); the plan is in [browser-engine-plan.md](browser-engine-plan.md). External pull requests are not accepted for now.

## License

[MIT](LICENSE). The licences of all third-party packages, fonts and vendored test data are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
