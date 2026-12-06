# ManagedWebEngine
[![CI](https://github.com/BernhardPollerspoeck/ManagedWebEngine/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/BernhardPollerspoeck/ManagedWebEngine/actions/workflows/ci.yml)

**An embeddable web browser engine written in managed .NET: HTML, CSS, JavaScript, layout, rendering and networking as swappable modules behind clean contracts.**

![The demo window with the F12 inspector open: the start page rendered by ManagedWebEngine, the h1 selected in the DOM tree, highlighted in the page, and its matched CSS rules on the right](docs/images/demo-inspector.png)

*The demo window (Avalonia) with the built-in F12 inspector: DOM tree, highlight in the page and matched CSS rules. Screenshot taken by the demo's own test on Avalonia's headless platform, through `tests/update-readme-images.sh`.*

ManagedWebEngine is delivered as an SDK (NuGet packages) for embedding into .NET applications. It is not a finished browser.

## Why

- **Managed .NET end to end.** The engine is C# on .NET 11: no Chromium, no C++ core. Native code is limited to well-known building blocks such as Skia and HarfBuzz.
- **Memory-safe by design.** The DOM, style, layout and pipeline are managed code.
- **Swappable modules.** Every module is a contract (`*.Abstractions`) plus one or more implementations. Contracts contain only the engine's own types, so the HTML parser, CSS engine, text shaper, paint backend, network stack or script engine can be replaced one by one.
- **Host-agnostic.** The engine is a UI-free library: pixels out, input, window size and navigation in. Engine and host talk through asynchronous, serializable messages, which is why the engine can also run in its own process.
- **Windows and Linux.** Both are target systems (no macOS).
- **MIT licensed**, with only permissive third-party building blocks.

## Gallery

Every image below was rendered by ManagedWebEngine itself from a reference page of the test suite, with the headless host, the embedded fonts and no manual editing. One script regenerates all README images (the gallery and the demo window above) into `docs/images/`:

```bash
tests/update-readme-images.sh
```

(It renders each page with `--width 1024 --height 100 --scale 2 --full-page`, the bidi and writing-modes pages with `--width 680`; `--full-page` grows the viewport to the document's height, so each image ends where the page ends. The WebGPU page renders on the adapter the engine finds, SwiftShader where the machine has no GPU driver.)

| | |
|---|---|
| ![Linear, radial and conic gradients](docs/images/gradients.png) | ![Box shadows and text shadows](docs/images/shadows.png) |
| **Linear, radial and conic gradients** on backgrounds, with rounded corners (`backgrounds/gradient-hero`) | **Box and text shadows:** soft, hard, spread and inset shadows, glowing text and links (`shadows/cards-button-heading`) |
| ![SVG images](docs/images/svg-images.png) | ![2D transforms](docs/images/transforms.png) |
| **SVG images** as `<img>` and CSS background, rasterised at the size they are drawn (`svg-images/svg-images`) | **2D transforms:** rotate, translate, scale and skew (`transforms/transforms`) |
| ![Mixed-direction Hebrew, Arabic and English text](docs/images/bidi.png) | ![CSS grid with explicit lines, spans and dense auto-placement](docs/images/grid.png) |
| **Bidirectional text:** Hebrew and Arabic shaped with HarfBuzz, own UAX #9 bidi, `dir`, `bdo` and `bdi` (`bidi/mixed`) | **CSS grid:** explicit lines, spans, sparse and dense auto-placement, item alignment (`grid/spanning-items`) |
| ![A bar chart and a line chart drawn on a 2D canvas](docs/images/canvas.png) | ![A textured cube rendered with WebGPU](docs/images/webgpu.png) |
| **2D canvas:** a bar, a line and a doughnut chart drawn by a script, with gradients, dashed lines, shadows and text (`canvas/chart`) | **WebGPU:** a textured cube with a depth buffer, its matrix filled by a compute pass, through wgpu-native (`webgpu/cube`) |
| ![clip-path shapes and masks](docs/images/clip-and-mask.png) | ![3D transforms: a flip card, a perspective row and a tilted hero](docs/images/transforms-3d.png) |
| **clip-path and masks:** circle, polygon, inset, ellipse, path, xywh and rect shapes, a slanted hero, fade-out text, SVG icon masks, PNG alpha, luminance and composited masks (`effects/clip-and-mask`) | **3D transforms:** a flip card with `preserve-3d` and hidden back faces, a row in `perspective`, a tilted hero image (`transforms/3d`) |
| ![Inline SVG icons, a sprite sheet and a logo](docs/images/inline-svg.png) | ![A newspaper article in three balanced columns with a spanning headline and column rules](docs/images/multicol.png) |
| **Inline SVG:** em-sized icons with `fill: currentColor` in coloured links, a sprite sheet through `<use>`, a logo scaled by CSS (`svg-images/inline-svg`) | **Multi-column layout:** balanced columns, a spanning headline, column rules and a figure that is not split (`multicol/article`) |
| ![The Counter page of the Blazor WebAssembly template app after three clicks](docs/images/blazor-counter.png) | ![Cards with titles and teasers clamped to one, two and three lines](docs/images/line-clamp.png) |
| **Blazor WebAssembly:** the unchanged template app, .NET running as WebAssembly inside the engine, after three clicks on the Counter page (from `BlazorTests`, not a reference page) | **Line clamping:** card titles and teasers clamped to one, two or three lines with an ellipsis, legacy `-webkit-line-clamp` and standard `line-clamp`, across nested blocks and in right-to-left text (`block-inline/line-clamp-cards`) |
| ![Vertical sidebar labels and a vertical heading](docs/images/writing-modes.png) | |
| **Writing modes:** sidebar labels in `vertical-rl` and `vertical-lr` and a vertical heading with flow-relative margins and borders (`writing-modes/sidebar-label`) | |

## What works today

- **HTML:** parsing with AngleSharp into the engine's own DOM (WHATWG names and semantics), encoding sniffing, iframes (`src` and `srcdoc`, nested; the `sandbox` attribute turns their scripts off).
- **CSS cascade and values:** user-agent style sheet, author style sheets (inline and external), selectors and the dynamic pseudo-classes (`:hover`, `:focus`, ...), the form pseudo-classes (`:checked`, `:indeterminate`, `:default`, `:disabled`, `:enabled`, `:required`, `:optional`, `:read-only`, `:read-write`, `:placeholder-shown`, `:valid`, `:invalid`, `:in-range`, `:out-of-range`, `:user-valid`, `:user-invalid`), `:target`, `:lang()`, `:dir()`, `:has()` with relative selectors and `::placeholder`, custom properties and `var()`, `calc()`, `min()`, `max()`, `clamp()`, `@media`, `@supports` and `@layer`, native CSS nesting (`&`, implicit nesting, nested at-rules), container queries (`container-type`, `container-name`, `@container` with size conditions, the `cq*` units), presentational hints of legacy HTML.
- **Shadow DOM:** `attachShadow` (open and closed, `delegatesFocus`, named and manual slot assignment), slots with `slotchange`, `assignedNodes`/`assignedElements`/`assign`, event retargeting with `composed` and `composedPath()`, `getRootNode`, style sheets per shadow root (`<style>`, `<link rel=stylesheet>` and constructable `CSSStyleSheet`s in `adoptedStyleSheets`), `:host`, `:host()`, `:host-context()` and `::slotted()` in the scoping cascade; style, layout, focus and the accessibility tree follow the flat tree. Not yet: declarative shadow DOM, `::part`.
- **Layout:** block and inline, flexbox, grid, multi-column layout (`columns`, `column-count`, `column-width`, balanced or sequential `column-fill`, `column-span: all`, column rules, `break-before`/`break-after`/`break-inside` with column values; text lines split between columns, images and table rows move whole), tables (including collapsed borders and spans), floats, absolute, fixed and sticky positioning, stacking contexts and `z-index`, sizing keywords, inner scroll containers with scrollbars, multi-line clamping with an ellipsis (`line-clamp`, and `-webkit-line-clamp` on `display: -webkit-box`). Writing modes: `writing-mode: vertical-rl` and `vertical-lr` for block containers in a horizontal page (lines top to bottom, blocks right to left or left to right, CJK upright and Latin turned, `text-orientation`, borders, padding and margins on their physical sides, the height fit to the text or the viewport) and the flow-relative properties (`margin-inline`, `padding-block`, `inset-inline-start`, `inline-size`, `max-block-size`, ...); flexbox, grid, tables and multi-column layout lay out as horizontal-tb, and `sideways-*` only turns every character.
- **Lists and generated content:** `::before`, `::after` and `::marker` with `content` (strings, `counter()`, `counters()`, `open-quote`, `close-quote`), CSS counters (`counter-reset`, `counter-increment`, `counter-set`, nested scopes) and the `list-item` counter behind `<ol>`/`<li>` numbering (`start`, `reversed`, `value`), decimal, alphabetic and roman list styles, `list-style-image` (`url()` and gradients, falling back to `list-style-type`), `quotes` (nested, `auto` from the language).
- **Text:** HarfBuzz shaping, font fallback with embedded Noto fonts (Latin, Hebrew, Arabic, Mono), own UAX #14 line breaking and UAX #9 bidi, font variants and features, web fonts via `@font-face` (TTF, OTF, WOFF 1.0, WOFF2), text selection with copy.
- **Images and paint:** PNG, JPEG, GIF and WebP, responsive images (`srcset` with `w` and `x` descriptors, `sizes` with media conditions and `calc()`, `<picture>` with `<source media>` and `type`, AVIF sources skipped; chosen for the viewport and the device pixel ratio times zoom, chosen again when they change, `img.currentSrc`), SVG images, inline SVG in HTML (icons with `fill: currentColor`, sprite sheets through `<use>`, logos scaled by CSS; rasterised with Svg.Skia), layered backgrounds and `background-clip: text`, linear, radial and conic gradients, box and text shadows, outlines, 2D and 3D transforms (`perspective`, `transform-style: preserve-3d` sorted back to front by centre depth without plane splitting, `backface-visibility: hidden` inside and outside 3D contexts; hit testing, `getBoundingClientRect` (with depth inside `preserve-3d`) and animations, also of `perspective` and `perspective-origin`, follow them), CSS filters (`filter` and `backdrop-filter` with blur, brightness, contrast, grayscale, hue-rotate, invert, opacity, saturate, sepia and drop-shadow; no SVG `<filter>` references), `mix-blend-mode` (all blend modes) and `isolation`, `clip-path` with the basic shapes (`inset()`, `circle()`, `ellipse()`, `polygon()`, `path()`, `xywh()`, `rect()`, with a reference box; it clips hit testing too), masks (`mask-image` with gradients, PNG and SVG images, `mask-size`, `-position`, `-repeat`, `-mode`, `-composite`, `-clip`, `-origin`, the `mask` shorthand and the `-webkit-mask-*` aliases; no references to SVG `<clipPath>` or `<mask>` elements), all painted with a SkiaSharp backend; a compositor that recomposes layers (transform, opacity, clip) without repainting.
- **Animations:** CSS transitions and `@keyframes` animations (`clip-path` shapes of the same kind interpolate).
- **Forms:** text fields, text areas, checkboxes, radio buttons, buttons and selects are rendered (or styled freely with `appearance: none`); text fields can be edited (caret, selection, clipboard); forms are submitted (GET and POST). File inputs (`accept`, `multiple`, `webkitdirectory`) ask the host for files (`FilePickerRequested` on `WebViewCore`, the system dialog in the demo window, a cancel without a handler); chosen files are posted as multipart, read by script through `input.files`, `FileReader` and `Blob.text()`/`arrayBuffer()`/`stream()`, and sent with `fetch`/XHR and `FormData`. The MCP server's `upload` tool chooses files. Files are read into memory as a whole.
- **Interaction:** `pointer-events: none` lets clicks, hover, the cursor and `elementFromPoint` go through to what is below; `<details>`/`<summary>` open and close by click, Enter and Space, with the `open` attribute, the `toggle` event, the disclosure triangle and exclusive accordions by `name`.
- **Dialogs and popovers:** `<dialog>` with `show()`, `showModal()`, `close()`, `requestClose()`, `returnValue` and the `cancel` and `close` events; `form method=dialog`; the popover API (`popover=auto` and `manual`, `showPopover()`, `hidePopover()`, `togglePopover()`, `beforetoggle` and `toggle`, `popovertarget` buttons, light dismiss and Esc); a top layer painted above everything with `::backdrop`; the `inert` attribute and the inert page behind a modal dialog (no clicks, no focus, no selection, not in the accessibility tree); `:modal` and `:popover-open`.
- **Graphics:** the 2D canvas (paths, `Path2D`, gradients, patterns, shadows, composite operations, text, `ImageData`, `ImageBitmap`, `toDataURL`/`toBlob`); WebGL 1 and WebGL 2 (`getContext('webgl')` and `getContext('webgl2')`) on OpenGL ES 2 and 3 through EGL (Mesa on Linux, ANGLE on Windows) with WebGL's own validation layer in front of the driver; WebGL 2 adds vertex array objects, instancing, 3D textures with `texStorage`, uniform buffer objects, samplers, queries, sync objects, transform feedback, multiple render targets, `blitFramebuffer`, multisampled renderbuffers and pixel pack and unpack buffers; WebGPU on wgpu-native (Vulkan, or GL as fallback) with render and compute pipelines. Without a driver WebGL and WebGPU are off and everything else works.
- **Media:** `<video>` and `<audio>` with their JavaScript API and the engine's own controls, played by the operating system's player: GStreamer on Linux, Media Foundation on Windows (hardware decoding, A/V sync). A missing GStreamer codec plugin shows a hint with the installation page of the distribution. Media Source Extensions (`MediaSource`, `SourceBuffer`) feed fragmented MP4 segment by segment, as adaptive players (hls.js, dash.js, Shaka) do, and Encrypted Media Extensions with the engine's own Clear Key (`org.w3.clearkey`: `requestMediaKeySystemAccess`, `MediaKeys`, `MediaKeySession`, the `encrypted` event) decrypt CENC (`cenc` and `cbcs`) segments before they reach the player.
- **Scripting and DOM bindings:** Jint runs classic scripts (inline, external, `defer`, `async`) and ES modules (`import`, dynamic `import()`, inline import maps) with time, statement, memory and recursion limits; `console`, timers, `queueMicrotask`; `alert`, `confirm` and `prompt` (the script waits for the host's answer) and `beforeunload` (asks before a page with unsaved changes is left; the host shows the dialogs, see `WebViewCore.JavaScriptDialogRequested`); the DOM bindings for `document`, nodes, elements, text, selector queries, `innerHTML`/`outerHTML`, `insertAdjacentHTML`, `element.style`, `dataset`, `MutationObserver` and `DOMException`.
- **Custom elements:** `customElements` (`define`, `get`, `getName`, `whenDefined`, `upgrade`), autonomous custom elements (`class extends HTMLElement`) and customized built-in elements (`extends: 'button'`, `is`, `document.createElement(name, {is})`), upgrades in document order, `connectedCallback`, `disconnectedCallback`, `adoptedCallback` and `attributeChangedCallback` with `observedAttributes`, and the `:defined` pseudo-class. A throwing constructor is reported to the console and leaves the element failed. Form-associated custom elements (`static formAssociated = true`): `attachInternals()` gives an `ElementInternals` with `setFormValue` (a string, a `File` or a `FormData`; submitted with the form in GET, POST and multipart and in `new FormData(form)`), `form`, `labels`, `willValidate`, `validity`, `validationMessage`, `setValidity` with a validation anchor, `checkValidity` and `reportValidity`; such elements are listed in `form.elements` and `fieldset.elements`, are disabled by a disabled fieldset, match `:invalid`, `:valid` and `:disabled`, are named by their labels and get `formAssociatedCallback`, `formResetCallback` and `formDisabledCallback` (`formStateRestoreCallback` is kept but never called: the engine restores no form state on back and forward). For every custom element, `ElementInternals` has `shadowRoot`, custom states (`internals.states`, matched by `:state()`) and the ARIA reflection (`internals.role`, `internals.ariaChecked`, ...), the default role and states screen readers get unless the element's own attributes override them; `disabledFeatures` (`internals`, `shadow`) is honoured. Not yet: scoped registries.
- **Events:** `EventTarget`, the event interfaces and `on*` handlers and attributes; mouse, keyboard, focus, input and loading events (`DOMContentLoaded`, `load`) fired from the host's input and the page's load.
- **Window APIs and web APIs:** `focus()`, `blur()`, `tabIndex` and `document.activeElement`, `getComputedStyle`, element geometry, scrolling, `requestAnimationFrame`, `matchMedia`, `navigator`, `location` and `history`; `fetch` with `Headers`, `Request`, `Response` (its `body` a `ReadableStream`; default streams with readers, no byte streams, tee or piping), `FormData`, `URLSearchParams`, `URL`, `Blob` and `File`, `TextEncoder`/`TextDecoder`, `XMLHttpRequest` (asynchronous), `WebSocket`, `EventSource` (Server-Sent Events, parsed as the stream arrives, reconnecting with `Last-Event-ID`, with CORS and credentials, in windows and workers); dedicated workers, `MessageChannel`, `structuredClone` (with transfer), `BroadcastChannel` (between the pages, frames and workers of one engine and origin) and service workers; `IntersectionObserver` (root element, document or viewport, `rootMargin`, thresholds, through scroll containers, clipping boxes and same-process iframes), `ResizeObserver` (content, border and device-pixel content box, the loop limit error in the console) and `requestIdleCallback` with `timeout`, so lazy loading, infinite scrolling and scroll-triggered effects work; an `<img>` whose `src` a script sets loads and fires `load` or `error`.
- **Automatic refresh:** `<meta http-equiv="refresh" content="5; url=/next">` and the `Refresh` response header navigate (history handling "replace") after the delay, which starts when the document has loaded; only the first valid one counts, a meta a script inserts later too; another navigation cancels it; `javascript:` and other URLs the browser does not fetch are ignored. The headless render ends on the page the refresh arrives at.
- **New windows and popups:** `window.open` (target names, `_self`/`_parent`/`_top`, size and position features, `noopener`/`noreferrer`), links and forms with `target=_blank` or a named target (`<base target>`, `rel=noopener`/`noreferrer`/`opener`), popup blocking without a click or key press (Chrome's 5 s of transient activation, a console warning), `window.opener`, `name`, `closed`, `close()`, `focus()` and `postMessage` between the windows of one engine (structured clone with transfer, `targetOrigin`, `event.source`), so "Sign in with …" popups work. The engine only asks: the host core's `NewWindowRequested` opens a window (the demo a new window, the test browser a second page, CDP a target with `openerId`) or declines it. Out of process a popup has no opener yet (as with noopener).
- **Web Crypto:** `crypto.getRandomValues` and `crypto.randomUUID` everywhere; in secure contexts (https, loopback, file) `crypto.subtle` with SHA-1/256/384/512, HMAC, AES-GCM/CBC/CTR/KW, PBKDF2, HKDF, ECDSA and ECDH (P-256, P-384, P-521), RSASSA-PKCS1-v1_5, RSA-PSS and RSA-OAEP: generate, import and export (raw, JWK, SPKI, PKCS #8), encrypt and decrypt, sign and verify, derive, wrap and unwrap, on the runtime's cryptography; keys survive `postMessage` and IndexedDB, in windows and workers.
- **WebAssembly:** an own compiler from WebAssembly to IL (RyuJIT makes the machine code) with the 2.0 core, 128-bit SIMD (on `Vector128<T>` with bit-exact results, checked against the SIMD files of the spec test suite) and exception handling (tags, `throw`, `throw_ref`, `try_table` with `catch`, `catch_ref`, `catch_all` and `catch_all_ref`, `exnref`; traps are not catchable; the legacy `try`/`catch`/`delegate` form is not compiled), and the JavaScript API in windows and workers: `WebAssembly.validate`, `compile`, `instantiate`, `compileStreaming` and `instantiateStreaming` (compiled off the page's thread), `Module`, `Instance`, `Memory` (its `buffer` is the memory itself, up to just under 2 GiB), `Table`, `Global`, `Tag` and `Exception` (thrown and caught across JavaScript and WebAssembly), `CompileError`, `LinkError` and `RuntimeError` (a trap with its stack in the console); i64 as BigInt, externref and funcref; a module can be posted to a worker; CSP `wasm-unsafe-eval`; the script time limit stops endless wasm loops. Threads: shared memories used by instances on several threads, the atomic instructions, `memory.atomic.wait32`/`wait64`/`notify` and `atomic.fence`; tail calls (`return_call`, `return_call_indirect`, `return_call_ref` as IL tail calls, so deep tail recursion keeps a constant stack), typed function references and GC (recursive types and subtyping, structs, arrays, i31, casts and `ref.eq`, as compilers of garbage-collected languages such as Kotlin/Wasm, Dart, J2Wasm and OCaml emit them; structs and arrays are .NET objects that the .NET GC collects), each checked against its files of the spec test suite. Not yet: a shared `Memory`'s buffer in JavaScript; v128 values cannot cross to JavaScript, as in the standard.
- **Blazor WebAssembly:** the `blazorwasm` template app (Home, Counter, Weather) loads and runs: .NET's runtime as WebAssembly on the engine's compiler, client-side routing over the history API, clicks into .NET and back, `HttpClient` over `fetch` with streamed response bodies; in process and out of process (sandboxed on Linux). Two bugs of Jint 4.6.2 are worked around for now by rewriting scripts (see CLAUDE.md). Not yet: Blazor AOT builds.
- **Networking and security:** HTTP and HTTPS on the runtime's `HttpClient`, a cookie jar (RFC 6265bis) that keeps persistent cookies across restarts in the demo window (session cookies end with the engine), an in-memory HTTP cache (RFC 9111 subset), a proxy per page; the same-origin policy, referrer policies, CORS (preflights and their cache, credentials, exposed headers), Content Security Policy (CSP Level 3), mixed content blocking and upgrading, HSTS, cross-origin isolation (`Cross-Origin-Opener-Policy` and `Cross-Origin-Embedder-Policy` with `require-corp` and `credentialless`, the CORP check of subresources, `crossOriginIsolated` in windows and workers, `SharedArrayBuffer` only in isolated pages and posted to their workers as the same memory, `Atomics.wait` refused on the window's thread), a URL check the host plugs in (for example Safe Browsing) with a warning page, and HTTP authentication: Basic (UTF-8) and Digest (MD5 and SHA-256, qop `auth`, nonce counting, stale nonces retried without asking) for routers, NAS boxes and protected admin pages. A top-level or frame navigation that gets a 401 asks the host (`WebViewCore.AuthenticationRequested`, also on the Avalonia, WPF and WinForms `WebView`s, answered at once or through a deferral), up to three attempts, and cancelling shows the server's 401 page; credentials in the URL (`https://user:pass@host/`) are tried first. Working credentials are kept in memory per origin and realm for the engine's lifetime (never on disk; out of process by the network process, so every renderer of the engine shares them) and sent again to the same protection space, Basic ones pre-emptively; subresources, `fetch` and XHR never ask. The demo window shows "Anmeldung erforderlich" with the site, the realm and a warning on connections that are not secure; `render`, the CDP server, the MCP server and the test browser cancel. NTLM, Negotiate and proxy authentication (407) are not supported.
- **Browser identity:** the engine names itself under its own name on every request and in `navigator.userAgent`, e.g. `ManagedWebEngine/0.1 (Linux; x86_64)` or, with the host's product (`EngineServices.UserAgent`, `UserAgentOptions`), `Vandle/2 ManagedWebEngine/0.1 (Windows; x86_64)`: no Mozilla, Chrome or Safari tokens and no Client Hints. The languages of the page's users go the same way (`UserAgentOptions.Languages`, e.g. `de-AT`, `de`, `en`; by default the system's UI culture, its neutral language and `en`): every request, WebSocket handshake and worker script carries them as `Accept-Language` (`de-AT,de;q=0.9,en;q=0.8`, q-values falling by 0.1 to at least 0.1; in Firefox's format, `de-AT,de;q=0.7,en;q=0.3`, while the tab is masked), a script's own `Accept-Language` in `fetch` and XHR wins, and `navigator.languages` is the list (`navigator.language` its first entry, in windows and workers). Only for sites the host puts on a page's mask list (`SetUserAgentMasks`, kept by the host after the person allowed it on the engine's warning page, `ShowUserAgentMaskWarning`) does the tab send Firefox's identity, for all its requests while it shows that site; the engine reports `UserAgentMaskRequested`, `UserAgentMaskActive` and `UserAgentMaskEnded` and draws no other UI. The web view core and the Avalonia `WebView` keep the list (`UserAgentMaskList`, by default one per process shared by all views), raise these as events and offer `ShowUserAgentMaskWarning()`, `EndUserAgentMask(site)` and a test mode (`UserAgentMaskTest`). In the demo window, "Seite funktioniert nicht?" next to the address bar opens a split view: the page as it is on the left ("Eigene Kennung"), a test load as Firefox on the right ("Als Firefox (Test)"), with "Rechts funktioniert" (the warning page appears in the tab, "Continue as Firefox" masks the site), "Geht beides nicht" (a hint that the cause is in the engine) and "Schließen". While the tab is masked, "Maskiert als Firefox" shows next to the address bar, and its menu ends the mask; the demo keeps the list in `ManagedWebEngine/UserAgentMasks.json` in the local app-data folder.
- **Downloads:** a file the page offers arrives as a file: `Content-Disposition: attachment`, a content type the engine does not show (zip, pdf, exe, ...), `<a download>` and generated content through `data:` and `blob:` URLs (`URL.createObjectURL`/`revokeObjectURL`; blob URLs load in `fetch`, XHR, images, links and navigations). The engine fetches it with the page's cookies and proxy, the page stays on its document, and the host decides: `WebViewCore.DownloadRequested` (also on the Avalonia `WebView`) accepts with a stream or path or cancels, with progress events; the demo window asks where to save and shows progress, the test browser hands it to your browser, the CDP server saves it for Playwright (`waitForEvent('download')`), `render` and the MCP server report it.
- **Find in page:** `WebViewCore.Find(text, FindOptions)`, `FindNext(forward)`, `StopFind(keepSelection)` and the event `FindResultChanged` (on the Avalonia, WPF and WinForms web views too) search the page's rendered text and its same-process iframes in document order, across inline elements and with white space as rendered, skipping hidden and inert text; case-insensitive unless match case is on. All matches are highlighted in yellow, the active one in orange and scrolled into view (also inside scroll containers); the search wraps around, follows changes of the page's text and ends on navigation; stopping can keep the active match as the selection. The demo window opens a find bar with Ctrl+F (the count, up and down, Enter and Shift+Enter, Esc). Cross-site iframes in other renderer processes are not searched.
- **Page icon:** the engine chooses the page's icon from `<link rel=icon>` (also `shortcut icon`) by `sizes` and `type` for 32 px at the device scale, SVG first, or falls back to `/favicon.ico` on http(s); it fetches it with the page's cookies and proxy, scales it to at most 64 px and sends it as PNG (`FaviconChanged`), again when a script changes the link. `WebViewCore.Favicon` (also on the Avalonia, WPF and WinForms `WebView`) holds it until the next navigation commits; the demo window shows it next to the address bar and as its window icon.
- **Storage:** `localStorage` and `sessionStorage` with storage events, `document.cookie`, IndexedDB and the Cache API; in memory, or in files per origin (the demo keeps them in its app-data folder).
- **Accessibility:** an accessibility tree with roles (HTML-AAM, ARIA), accessible names (accname 1.2), states and bounds; the Avalonia, WPF and WinForms `WebView`s expose it to screen readers (UI Automation, AT-SPI).
- **Process model and sandbox:** the engine can run out of process: one renderer process per page (named pipe or Unix domain socket, frames in shared memory) and one shared network process and one GPU process (WebGPU and WebGL, started on first use; a driver crash ends that process, not the pages, and the renderers need no GPU access); a crashed or hung renderer shows a crash page with Reload. Renderers are sandboxed: on Windows in an AppContainer and a job object, on Linux in their own namespaces with a seccomp-bpf filter. Site isolation puts cross-site iframes into renderer processes of their own.
- **Tooling:** a headless host that renders pages to PNG, a Chrome DevTools Protocol (CDP) server that Playwright attaches to (`connectOverCDP`), an MCP server so AI agents can use the engine as their browser (tools: `navigate`, `screenshot`, `read_page`, `read_tree`, `click`, `focus`, `type`, `select_option`, `scroll`, `back`, `forward`, `reload`, `handle_dialog`), a test browser as a web host (with a split view that compares a page with its own identity and masked as Firefox, and per-site Firefox masking for all its tabs), and the native F12 inspector with the Elements, Console, Network and Sources (JavaScript debugger with breakpoints and steps) tabs.
- **Host core:** `WebViewCore` (`ManagedWebEngine.Host.Core`, NuGet), the framework-neutral logic of a web view (connection, frames, navigation and history, zoom, scrolling, input, crash page state, accessibility mirror), so any UI framework embeds the engine with a thin wrapper; new web view features land there.
- **Skia host:** `ManagedWebEngine.Host.Skia` (NuGet) draws a `WebViewCore`'s frame, scrollbar and crash page into an `SKCanvas`, for custom integrations.
- **Avalonia controls:** `WebView` (navigation, history, events, zoom, screen readers, crash page; a wrapper of `WebViewCore`, reachable as `Core`) and `DevToolsView` (the F12 inspector), both as NuGet packages, plus a demo desktop app.
- **WPF control:** `WebView` for WPF (`ManagedWebEngine.Host.Wpf`, NuGet, Windows): the same scope as the Avalonia control (page, input with IME, scrolling, zoom, history, events, crash page, screen readers through UI Automation peers), a thin wrapper of `WebViewCore`, plus a WPF sample window. `DevToolsView` for WPF (`ManagedWebEngine.Host.Wpf.DevTools`, NuGet, Windows): the F12 inspector with the same Elements, Console, Network and Sources tabs as the Avalonia one, a view over the DevTools core; F12 docks it below the page in the WPF sample window.
- **WinForms control:** `WebView` (`ManagedWebEngine.Host.WinForms`, Windows: page display at the control's DPI, mouse, keyboard and IME input, scrolling, zoom, history, events, the crash page with Reload, screen readers through accessible objects; a wrapper of `WebViewCore`, reachable as `Core`) as a NuGet package, plus a WinForms sample window (`mwe-winforms-demo`, F12 docks the inspector below the page).
- **WinForms DevTools:** the F12 inspector as a WinForms user control, `DevToolsView` (`ManagedWebEngine.Host.WinForms.DevTools`, NuGet, Windows), with the tabs of the Avalonia inspector: Elements, Console, Network and Sources, a view over the DevTools core.
- **DevTools core:** the F12 inspector's logic without a UI framework (`ManagedWebEngine.Host.DevTools.Core`, NuGet): observable models and commands of the Elements, Console, Network and Sources tabs over the host messages; the Avalonia, WPF and WinForms `DevToolsView`s are views over it.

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
view.NewWindowRequested += (_, e) => e.NewWindow = OpenPopupWindow(e.Features).WebView.Core;   // or leave null: declined
view.ZoomFactor = 1.5;                                // 0.25 to 5
```

More in the package README: [src/Hosts/ManagedWebEngine.Host.Avalonia/README.md](src/Hosts/ManagedWebEngine.Host.Avalonia/README.md).

The WPF `WebView` (`ManagedWebEngine.Host.Wpf`, Windows) is used the same way; see [src/Hosts/ManagedWebEngine.Host.Wpf/README.md](src/Hosts/ManagedWebEngine.Host.Wpf/README.md) and the WPF sample window (`src/Hosts/ManagedWebEngine.Host.Wpf.Demo`, built for Windows as in [CLAUDE.md](CLAUDE.md#wpf-sample-window-desktop-app)).
The WinForms `WebView` (`ManagedWebEngine.Host.WinForms`) has the same members; see [src/Hosts/ManagedWebEngine.Host.WinForms/README.md](src/Hosts/ManagedWebEngine.Host.WinForms/README.md). Its sample window: `dotnet publish src/Hosts/ManagedWebEngine.Host.WinForms.Demo -c Release -r win-x64 --self-contained -p:EnableWindowsTargeting=true`.

## Architecture in a nutshell

The engine's own DOM (`ManagedWebEngine.Dom`) is the core. Every other module docks onto it through a contract project (`*.Abstractions`) and has one or more implementations. `ManagedWebEngine.Core` runs the pipeline (parse, style, layout, paint) and references only the contracts; which implementation is used is decided by the host in a small composition root. Hosts talk to the engine only through asynchronous, serializable host messages, in process or across the process boundary.

```mermaid
flowchart LR
    subgraph Contracts["Contracts (*.Abstractions)"]
        direction TB
        Net[Net] ~~~ Html[Html] ~~~ Css[Css] ~~~ Script[Script]
        Text[Text] ~~~ Images[Images] ~~~ Layout[Layout] ~~~ Paint[Paint]
        Gpu[Gpu] ~~~ Media[Media] ~~~ WebApi[WebApi] ~~~ UrlCheck[UrlCheck] ~~~ Sandbox[Sandbox]
    end
    Dom[(Own DOM)]
    Core[Core: pipeline and event loop]
    Impl["Implementations: HttpClient, Cookies, Cache, AngleSharp, Jint, HarfBuzz, Unicode, Skia, Svg, Layout, Compositor, WebGPU (wgpu), WebGL (EGL), Storage, GStreamer, Media Foundation, Security, Accessibility, Ipc, Sandbox (Windows, Linux)"]
    HostMsg[[Host messages]]
    Hosts["Hosts: Headless and CDP, Avalonia WebView and DevTools, WPF WebView and DevTools, WinForms WebView, Demos, Web host, MCP"]

    Contracts --> Dom
    Core --> Contracts
    Impl -. implement .-> Contracts
    Core --> HostMsg
    Hosts --> HostMsg
    HostMsg -. optional .- Renderer["Renderer processes over IPC (sandboxed, one per page or cross-site frame)"]
    Renderer --> Network[Network process]
```

The full design, the contracts and the dependency graph are in [docs/architecture/contracts.md](docs/architecture/contracts.md).

## Conformance

Snapshot of the committed baselines as of 2026-12-05:

| Suite | Passed | Runs in |
|---|---|---|
| [html5lib tree construction](tests/data/html5lib-tests) | **1704 of 1784** (95.5 %) | every run |
| [WPT reftests](tests/data/wpt) (`css/`: CSS2, backgrounds, flexbox, grid, text decoration, transforms, values, nesting, container queries, masking, multi-column; the reftests of `dom/` and `html/dom`, scripts included; the inline SVG reftests of `svg/`) | **4550 of 11209** (40.6 %) | only the WPT folders a change touches; all with `--wpt-all` (nightly) |
| [WPT testharness.js](tests/data/wpt), `dom/events` (its `.any.js` and `.window.js` tests included) | **209 of 741** subtests (28.2 %) | only the WPT folders a change touches; all with `--wpt-all` (nightly) |
| [WPT testharness.js](tests/data/wpt), every vendored page, incl. the `.any.js` and `.window.js` tests of DOM, HTML DOM, IndexedDB, URL, Encoding, WebCrypto, structured clone, BroadcastChannel, EventSource, WebAssembly (`wasm/jsapi`, `wasm/webapi`), the Clear Key pages of `encrypted-media`, blob URLs (`FileAPI/url`), downloads (`html/semantics/links/downloading-resources`) and the File API (`FileAPI`) | **14027 of 51834** subtests (27.1 %) | nightly only |
| [test262](tests/data/test262) (`language` and `built-ins`) | **44859 of 46373** (96.7 %) | nightly only |
| [WebAssembly spec tests](tests/data/wasm-spec) (core 3.0 with SIMD, exceptions, GC and tail calls; threads) | **48074 of 49731** assertions (96.7 %) | every run |
| [Acid2](tests/data/acid/acid2) | **not passed** (288047 of 480000 pixels differ, autotest run of 2026-12-04) | every run |

`tests/run-autotest.sh` runs the suites of every run and writes the numbers to `artifacts/autotest/report.md`; the WPT rows (all WPT reftests and testharness.js pages, #1282; every other run takes only the WPT folders it changes) and the rows marked "nightly only" come from `tests/run-autotest.sh --test262 --wpt-all --wpt-testharness-all`, which the nightly workflow ([ci/github-actions/nightly.yml](ci/github-actions/nightly.yml), daily once the owner has activated it, see [ci/github-actions/README.md](ci/github-actions/README.md)) runs. The nightly run also adds the conformance history: the passed share of each suite over time, drawn from the history of the baseline files, as `conformance-history.csv` and one SVG chart per suite.

## Performance

Speedometer 3.1 ([tests/data/speedometer](tests/data/speedometer), 2026-12-05, agent container, the default limits of 120 s per workload and 45 minutes): ManagedWebEngine **no score yet** (0 of 20 workloads finish). Since User Timing (#1288) the runner gets past `performance.mark`; in each of the 20 workloads it then waits in the suite's prepare step for the test frame it inserts by script, and that frame never loads (its `contentDocument` stays null, checked for every workload), so no workload's own code runs in the benchmark yet. Playwright's Chromium **3.55** in the same run (each workload in a fresh page, one iteration). The nightly workflow measures both with `tests/run-autotest.sh --speedometer`.

## Real sites

A fixed list of real websites ([tests/real-sites.txt](tests/real-sites.txt): Wikipedia, GitHub, Microsoft Learn, heise, ORF, the WordPress news blog, Hacker News, Reddit and the QSP sites) is rendered in ManagedWebEngine and in Playwright's Chromium at 1280×800, side by side: load status and time, console and script errors, failed requests and web fonts, and a rough pixel similarity. The nightly workflow runs it with `tests/run-autotest.sh --real-sites`; the report is `real-sites/summary.md` in its artifact.

## Roadmap

Not done yet, from [browser-engine-plan.md](browser-engine-plan.md) and the open epics:

- **Media and DRM:** PlayReady through Media Foundation on Windows as the next key system of Encrypted Media Extensions; Widevine later, if Google agrees.
- **Own building blocks:** a JavaScript engine of our own that compiles to IL, our own HTTP/1.1, HTTP/2 and TLS, our own HTML and CSS parsers, each behind the existing contracts.
- **WebAssembly:** a shared `Memory`'s buffer in JavaScript.
- **Web APIs:** WebRTC (libdatachannel), passkeys (WebAuthn, with the Windows system API and libfido2 on Linux).
- **Internationalization:** vertical writing modes inside a vertical parent and for flexbox, grid and tables; vertical text selection, caret and scrolling from the right; `text-combine-upright` and ruby.
- **DevTools and agents:** the Performance and Memory tabs of F12, the engine rendering the Chrome DevTools frontend itself; per-domain permissions and confirmation before actions for agents.
- **Built in natively:** an ad blocker and a password manager (no WebExtensions API).
- **More conformance:** Acid1 and Acid3, Speedometer, JetStream and MotionMark.

## Contributing

Build, test and architecture rules are in [CLAUDE.md](CLAUDE.md); the plan is in [browser-engine-plan.md](browser-engine-plan.md). External pull requests are not accepted for now.

## License

[MIT](LICENSE). The licences of all third-party packages, fonts and vendored test data are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
