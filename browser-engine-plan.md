# ManagedWebEngine: Planning

As of: 2026-11-30

## Idea

A browser engine of our own in .NET, built by AI workers through HuAIBridge. The engine is the showpiece, the coordination behind it is the product. However far it gets, every intermediate state can be shown and measured.

Why it works as a demo:

- **Decomposable:** The modules map almost 1:1 to work packages with clear interfaces.
- **Objectively measurable:** Web Platform Tests and test262 produce percentages nobody can talk up.
- **Visible:** "Now renders Wikipedia" is a better demo image than any dashboard.
- **Closes the loop:** Agents build a browser that agents then operate.

Point of comparison: Cursor did a similar demo in early 2026 and was picked apart over verifiability.

## Core decisions

| Topic | Decision |
|---|---|
| Name | ManagedWebEngine (free on GitHub and NuGet as of 2026-11-30) |
| Repo | github.com/BernhardPollerspoeck/ManagedWebEngine, public, MIT |
| Description | An embeddable web browser engine written in managed .NET. HTML, CSS, JavaScript, rendering and networking as swappable modules behind clean contracts. Memory-safe by design, no C++ core. |
| Platform | .NET |
| Target systems | Windows and Linux, no Mac |
| Form | Embeddable engine as an SDK (NuGet), not a finished browser |
| Building blocks | Use open source parts, replaceable module by module with our own |
| Engine license | Open source, MIT |
| Vandle | stays closed source, uses the engine later |
| HuAIBridge | stays closed source |
| Chromium | No Chromium as browser or fallback. Libraries from its ecosystem (Skia, ANGLE, Dawn) remain building blocks, the sandbox code remains a reference |
| Codecs | those of the operating system |
| JS engine | our own in the long run, compiling to IL |
| Extensions | no WebExtensions API, ad blocker and password manager built in natively |
| Widevine | ask Google later, once it runs |
| Web Push | parked |

## Modules

- Networking (HTTP transport, TLS, proxy)
- HTML parser and DOM
- CSS (parser, cascade, style)
- JavaScript engine
- Web APIs (storage, workers, service workers, WebSockets, WASM)
- Rendering (layout, text, paint, compositing)
- Graphics (images, canvas, WebGL, WebGPU)
- Media (audio/video, MSE, EME)
- WebRTC
- Security (same-origin, CORS, CSP, certificate validation)
- URL check
- Passkeys (WebAuthn)
- Process model and sandbox
- DevTools protocol (CDP)
- Agent control (MCP)
- Accessibility
- Internationalization
- Hosts (headless, demo runtime, Avalonia control)
- Conformance and tests

## Architecture and modularity

Every module consists of one abstraction project (the contract) and one or more implementation projects. That makes step-by-step replacement possible.

Approach: first hang ready-made building blocks behind the abstractions so that something renders early. Then replace module by module with our own. WPT and test262 run against the contracts and show on every swap whether things got better or worse.

Rules:

- **Own types in the contracts.** As soon as a type from a third-party library appears in an interface, the module is no longer swappable. Our own DOM is the core, everything else docks onto it.
- **Coarse seams are easy:** networking, parser (bytes in, DOM out), paint backend (display list in, pixels out), hosts, media backend.
- **Fine seams are the hard ones:** JS to DOM (bindings) and DOM to style/layout. These are called millions of times per page, so where the cut is made decides performance.
- **Keep contracts between engine and host message-capable:** asynchronous and serializable. Then the process boundary can be introduced later without a rebuild. This is the one decision that cannot be retrofitted.
- **The abstraction projects are the boundaries of the work packages.** Every AI worker gets a contract and a test suite, nobody needs to know the whole.

## Repo structure (example)

Per module one folder with the contract, the first implementation and room for our own later one.

```
ManagedWebEngine/
├─ src/
│  ├─ Core/
│  │  ├─ ManagedWebEngine.Dom                        own DOM, core types of all contracts
│  │  └─ ManagedWebEngine.Core                       pipeline, event loop, wiring
│  ├─ Net/
│  │  ├─ ManagedWebEngine.Net.Abstractions           HTTP transport, secure connection, proxy
│  │  ├─ ManagedWebEngine.Net.HttpClient             first implementation
│  │  └─ ManagedWebEngine.Net.Native                 later: own HTTP and TLS
│  ├─ Html/
│  │  ├─ ManagedWebEngine.Html.Abstractions
│  │  ├─ ManagedWebEngine.Html.AngleSharp            first implementation
│  │  └─ ManagedWebEngine.Html.Native                later
│  ├─ Css/
│  │  ├─ ManagedWebEngine.Css.Abstractions
│  │  ├─ ManagedWebEngine.Css.AngleSharp             first implementation
│  │  └─ ManagedWebEngine.Css.Native                 later
│  ├─ Script/
│  │  ├─ ManagedWebEngine.Script.Abstractions
│  │  ├─ ManagedWebEngine.Script.Jint                first implementation
│  │  ├─ ManagedWebEngine.Script.IL                  later: own engine, compiles to IL
│  │  └─ ManagedWebEngine.Bindings                   JS to DOM
│  ├─ WebApi/
│  │  ├─ ManagedWebEngine.WebApi.Abstractions
│  │  ├─ ManagedWebEngine.WebApi.Storage
│  │  ├─ ManagedWebEngine.WebApi.Workers
│  │  └─ ManagedWebEngine.WebApi.WebSockets
│  ├─ Rendering/
│  │  ├─ ManagedWebEngine.Layout.Abstractions
│  │  ├─ ManagedWebEngine.Layout                     own layout
│  │  ├─ ManagedWebEngine.Text.Abstractions
│  │  ├─ ManagedWebEngine.Text.HarfBuzz
│  │  ├─ ManagedWebEngine.Paint.Abstractions
│  │  ├─ ManagedWebEngine.Paint.Skia
│  │  └─ ManagedWebEngine.Compositor
│  ├─ Gpu/
│  │  ├─ ManagedWebEngine.Gpu.Abstractions
│  │  ├─ ManagedWebEngine.Gpu.WebGpu                 Dawn or wgpu
│  │  └─ ManagedWebEngine.Gpu.WebGl                  ANGLE
│  ├─ Media/
│  │  ├─ ManagedWebEngine.Media.Abstractions         media backend
│  │  ├─ ManagedWebEngine.Media.MediaFoundation      Windows
│  │  ├─ ManagedWebEngine.Media.GStreamer            Linux
│  │  ├─ ManagedWebEngine.Drm.Abstractions
│  │  ├─ ManagedWebEngine.Drm.ClearKey
│  │  └─ ManagedWebEngine.Drm.PlayReady              Windows
│  ├─ Rtc/
│  │  ├─ ManagedWebEngine.Rtc.Abstractions
│  │  └─ ManagedWebEngine.Rtc.LibDataChannel
│  ├─ Security/
│  │  ├─ ManagedWebEngine.Security                   same-origin, CORS, CSP
│  │  ├─ ManagedWebEngine.UrlCheck.Abstractions      filled in by the host
│  │  ├─ ManagedWebEngine.Auth.Abstractions          authenticator for passkeys
│  │  ├─ ManagedWebEngine.Auth.Windows               system API
│  │  └─ ManagedWebEngine.Auth.Fido2                 hardware keys on Linux
│  ├─ Process/
│  │  ├─ ManagedWebEngine.Ipc
│  │  ├─ ManagedWebEngine.Sandbox.Abstractions
│  │  ├─ ManagedWebEngine.Sandbox.Windows
│  │  └─ ManagedWebEngine.Sandbox.Linux
│  ├─ Accessibility/
│  │  └─ ManagedWebEngine.Accessibility
│  ├─ Tooling/
│  │  ├─ ManagedWebEngine.Cdp                        DevTools protocol
│  │  └─ ManagedWebEngine.Mcp                        agent control
│  └─ Hosts/
│     ├─ ManagedWebEngine.Host.Abstractions
│     ├─ ManagedWebEngine.Host.Headless
│     ├─ ManagedWebEngine.Host.Demo
│     └─ ManagedWebEngine.Host.Avalonia
├─ tests/
│  ├─ ManagedWebEngine.Contracts.Tests               contract tests, run against every implementation
│  ├─ ManagedWebEngine.Conformance.Wpt
│  ├─ ManagedWebEngine.Conformance.Test262
│  ├─ ManagedWebEngine.Conformance.Html5Lib
│  └─ ManagedWebEngine.Benchmarks
└─ data/
   └─ site-overrides                                 per-site exception list, as data
```

## Engine as an SDK

The engine is a UI-free library with two narrow edges:

- **Out:** pixels onto a Skia surface
- **In:** input events, window size, navigation

Everything above that is the host's job:

| Host | Purpose |
|---|---|
| Headless | no window, CDP only. Runs for Playwright, WPT and test262. First and most important host |
| Demo runtime | one window, address bar |
| Avalonia control | for Vandle, where tabs, history and the rest already exist |

## Building blocks and licenses

| Module | Starting block | License |
|---|---|---|
| HTML/CSS/DOM | AngleSharp | MIT |
| JavaScript | Jint | BSD-2-Clause |
| Paint | SkiaSharp | MIT (Skia BSD-3) |
| Text shaping | HarfBuzzSharp | MIT (HarfBuzz MIT-style) |
| Host UI | Avalonia | MIT |
| Networking | HttpClient from the runtime (TLS, HTTP/3) | MIT |
| WebGPU | Dawn or wgpu via Silk.NET | BSD-3 or MIT/Apache |
| WebGL | ANGLE via Silk.NET | BSD |
| WebRTC | libdatachannel | MPL-2.0 |
| Media | Media Foundation, GStreamer | operating system |
| Hardware keys on Linux | libfido2 | BSD-2-Clause |
| Tests | Playwright (not shipped) | Apache-2.0 |

All permissive and compatible with closed source, notices go on the About page. Double-check licenses in the respective repo before integrating.

Do not use: SIPSorcery. Since May 2025 an additional BDS clause is attached to its BSD-3 license, so it is no longer a standard open source license.

What remains to be built ourselves is mainly layout, because nothing ready-made exists for it in .NET, plus the wiring.

## Networking

Two contracts stacked on top of each other:

- **HTTP transport:** first implementation is the HttpClient from the runtime.
- **Secure connection (TLS):** raw connection in, encrypted stream plus negotiated protocol and certificate chain out. First implementation is the system TLS.

HttpClient does not accept a TLS implementation injected from outside. With our own TLS implementation, HTTP/1.1 and HTTP/2 therefore also come from our own hand. HTTP/3 is a special case because QUIC has its TLS built in: there the whole QUIC library gets swapped.

Proxy: route per tab or per request, including the agent sessions.

## JavaScript engine

Start with Jint (pure interpreter without JIT, enough for light scripting, orders of magnitude slower than V8 on JS-heavy pages).

Our own engine later. .NET takes away the two hardest parts:

- **Garbage collector:** comes from the runtime.
- **JIT:** translate JS to IL, RyuJIT produces the machine code.

What remains: parser, IL emitter, object model techniques (hidden classes, inline caches) and the standard library. Jurassic and YantraJS show that the approach holds. V8 level is out of reach, clearly above Jint is realistic.

Debugger support (breakpoints, stepping) has to be planned in from the start.

## Graphics

- **WebGPU:** the easier one. Dawn and wgpu share the same C interface (webgpu.h), almost 1:1 with the JS API. Pass the JS bindings through, hang the texture into the compositor. A rewarding early showpiece.
- **WebGL:** at its core OpenGL ES. ANGLE as a native library with a validation layer in between. More legwork, not a research topic.

## Media

Embed the OS player instead of building our own pipeline. One contract "media backend", two implementations:

| Platform | Backend | Brings along |
|---|---|---|
| Windows | Media Foundation Media Engine | MSE, EME with PlayReady, hardware decoding, A/V sync |
| Linux | GStreamer | everything unencrypted with hardware decoding, no DRM |

Only the video element with its JS APIs is built ourselves. The compositor has to be able from the start to blend in surfaces that the system renders directly, because protected frames never pass through Skia.

Codecs on Linux: if a GStreamer plugin is missing, the engine shows a hint with a link to the installation page for the distribution instead of a black box.

## DRM

Order:

1. **Build Clear Key ourselves.** License-free, mandatory part of the specification, covers the EME tests in WPT. This produces the EME machinery into which every further module is plugged later.
2. **PlayReady via Windows** (Media Foundation). To clarify: whether the route without a license agreement of our own also applies to a normal desktop app.
3. **Ask Google for Widevine**, later, once it runs. The only route on Linux. Chances are low, there are no public criteria. In our favor: a GmbH as contracting party, a closed signed binary (Vandle), the module in its own isolated process, presentable user numbers from Vandle.
4. **The services themselves** decide which browsers they deliver what to.

Steps 1 and 2 are in our own hands, 3 and 4 are not.

Linux until then: when the engine detects a Widevine request, it offers "open in system browser".

A written rejection from Google would be the basis for a complaint to the EU Commission or the Austrian Federal Competition Authority. As leverage in the long run, not as a route to the goal.

## Acceptance by websites

There is no registry and no application. Trust only comes through adoption, until then there will be a captcha more often.

- **Be correct and consistent.** The checks by Cloudflare and others are JS tasks. The real lever is conformance.
- **User agent:** the engine names itself under its own name (`ManagedWebEngine/0.1 (Linux; x86_64)`, with the host's product in front), with no "Mozilla", "Chrome" or "Safari" tokens. Only for a site the person explicitly allowed after comparing both versions does a tab send Firefox's identity (no Client Hints expected from Firefox); the host keeps that list (#1274, the owner's decision, which replaces "carry Chrome/… and Safari/… for compatibility").
- **TLS fingerprint:** the system TLS looks like a program, not like a browser. Accept for now, solvable later through our own TLS implementation.
- **Per-site exception list:** as data, not as code. Only comes into being once users report specific sites.
- **Google login:** unpredictable. Whether Google lets a new engine through only shows by trying.

## URL check (Safe Browsing)

The engine only ships the contract "URL check", the host fills it in or leaves it empty. Keys and terms of use are the business of the respective host.

Google's free interface is for non-commercial purposes only. Vandle is and stays free and ad-free and does not actively promote anything, so its use is defensible. The links to the company in the suggestions can be removed if needed.

## Passkeys

No third-party agreement needed.

- **In the engine:** the WebAuthn API for pages. Security-critical, because the engine guarantees that a passkey is only offered to the right domain.
- **Windows:** one system API covers Hello, hardware keys and registered password managers.
- **Linux:** hardware keys via libfido2.
- **Option through the host:** Vandle keeps passkeys itself in its encrypted store and syncs them. That would close the Linux gap.

## Isolation and sandbox

Managed code rules out the memory errors that make up the bulk of the vulnerabilities in Chrome. What stays attackable: the native parts (Skia, HarfBuzz, ANGLE/Dawn, OS codecs), logic errors in same-origin handling and side channels such as Spectre.

Stages:

1. **One process.** Enough for the demo.
2. **Process per tab,** plus separate processes for GPU and network. Crash isolation. IPC over pipes, frames over shared memory.
3. **OS sandbox around the renderers:** AppContainer and job objects (Windows), seccomp and namespaces (Linux). Via P/Invoke, with Chromium's sandbox code as reference.
4. **Site isolation:** foreign iframes in their own processes. The only truly hard part.

The renderer needs dynamic code generation because the JS engine compiles to IL. The sandbox has to allow that, and Native AOT is off the table for the renderer.

## Security updates

Dependencies are scanned, plus nightly CVE checks. Vulnerabilities in Skia and the like arrive through the advisory on the NuGet package (as happened with the libwebp vulnerability in 2023 for SkiaSharp).

Two limitations:

- **Delay:** the mapping to the NuGet package is done by hand, and the fix only arrives with the next package version.
- **Only the prominent ones:** smaller Skia fixes are not guaranteed to get a notice on the package.

That is enough for the demo. The time window becomes relevant once the engine in Vandle is let loose on arbitrary sites.

## DevTools, Playwright, agent control

- **CDP** is the shared protocol for all three.
- **Playwright:** attaches via CDP. Existing Playwright tests run against the engine, and the AI workers test their own browser with standard tooling.
- **F12:** a native inspector in Avalonia that talks directly to the engine, in Vandle a tab type like any other. Elements, Styles, Console, Network first, debugger after that, Performance and Memory later. Milestone: the engine renders the open Chrome DevTools frontend itself.
- **Agent control:** immediately through the Playwright MCP server as soon as CDP is in place. Natively through an MCP server of our own in the host (navigate, click, type, read page, screenshot). The agent reads through the accessibility tree, layout boxes and load state are exact queries, and per-domain permissions and confirmation before actions sit inside the engine.

## WebRTC

As the last module. Start with libdatachannel (data channels and media transport, capture and codecs to be wired up ourselves). Alternative: libwebrtc (BSD-3, complete, laborious build).

A ready-made libwebrtc build with a C API (way 1) was evaluated in #1489: none qualifies, see `docs/investigations/webrtc-libwebrtc.md`.

## Tests and benchmarks

| Area | Suite |
|---|---|
| HTML, CSS, DOM, Fetch, CORS, CSP, storage, workers, accessibility, EME | Web Platform Tests (wpt.fyi) |
| JavaScript | test262 |
| HTML parser | html5lib-tests |
| Milestone images | Acid1, Acid2, Acid3 |
| WASM | WebAssembly spec tests |
| Text | Unicode test files (bidi, line breaking, grapheme), text-rendering-tests |
| Images | PngSuite, suites for JPEG, WebP, AVIF |
| TLS | badssl.com |
| HTTP/2 | h2spec |
| HTTP/3 | QUIC Interop Runner |
| HTTP cache | cache-tests.fyi |
| Web app performance | Speedometer |
| JS throughput | JetStream |
| Graphics | MotionMark |
| CDP | Playwright's own test suite |

For the demo: WPT and test262 as a percentage curve over time, Acid2 as an image, Speedometer as a number against Chrome.

## Vandle

- The engine arrives as an Avalonia control, no C++ host needed.
- Routing per connection sits directly in our own network stack, matching the core idea.
- Without Chromium the engine has to carry everyday web use. WPT percentage and Speedometer are the numbers that decide the switch.
- Realistic first: static pages, docs, blogs, admin interfaces, simple forms. Heavy web apps will take a long time.
- "Replaces the browser completely" only holds on Linux with Widevine.

## Open source

- Engine open under MIT: the demo needs verifiability, an SDK lives from being embedded, and it brings reach in the .NET community.
- Keep PRs closed at first.
- If external PRs are accepted later and a license change should stay possible: CLA from then on.

## Open points

In the hands of others:

- Widevine (ask Google once user numbers are available)
- Google login in a new engine
- Whether streaming services deliver to an unknown browser

To clarify:

- PlayReady use for desktop apps without a license agreement of our own
- Double-check the licenses of the building blocks in their repos
- Web Push, when the time comes
- Secure the NuGet ID with a placeholder package, then reserve the prefix
