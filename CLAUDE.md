# CLAUDE.md

Rules for developers and agents working in this repository. The full plan is in `browser-engine-plan.md`; where this file and the plan differ, ask instead of deciding.

## What this repo is

ManagedWebEngine is an embeddable browser engine in managed .NET, delivered as an SDK (NuGet packages). It is not a finished browser. Target systems are Windows and Linux, no Mac. License: MIT.

## Stack

- .NET 11 (`net11.0`), C#.
- xUnit v3 for all test projects.

## Layout

There is no code yet. The first code ticket creates the solution and the first projects, and keeps the commands in this file true. The target layout comes from the plan (section "Repo structure (example)"):

```
ManagedWebEngine.sln                  one solution file in the repo root
src/<Area>/ManagedWebEngine.<Module>.Abstractions   the contract of a module
src/<Area>/ManagedWebEngine.<Module>.<Implementation>   one or more implementations
src/Core/ManagedWebEngine.Dom         own DOM, core types of all contracts
tests/                                unit tests, contract tests, conformance, benchmarks
data/                                 data files, e.g. the per-site exception list (data/site-overrides)
```

Areas in the plan: Core, Net, Html, Css, Script, WebApi, Rendering, Gpu, Media, Rtc, Security, Process, Accessibility, Tooling, Hosts. Test projects in the plan: `ManagedWebEngine.Contracts.Tests`, `ManagedWebEngine.Conformance.Wpt`, `ManagedWebEngine.Conformance.Test262`, `ManagedWebEngine.Conformance.Html5Lib`, `ManagedWebEngine.Benchmarks`.

## Commands

Planned. They are valid once the solution exists:

```
dotnet restore
dotnet build -c Release
dotnet test -c Release
dotnet pack -c Release -o artifacts/
```

- Build output: libraries under each project's `bin/`, NuGet packages under `artifacts/`.
- No program starts yet. The hosts (Headless, Demo runtime, Avalonia control) come later. Whoever adds a host adds to this file how it builds and which program starts (and, for a desktop app, its short name of lower-case letters, digits and hyphens).

## Test rules

- Every ticket that changes behaviour adds or updates unit tests (xUnit v3).
- Every ticket that adds or changes a contract (a `*.Abstractions` project) adds contract tests in `tests/ManagedWebEngine.Contracts.Tests`. They run against every implementation of that contract, e.g. as theories over the implementations.
- Every ticket that changes what a person sees (rendering, layout, paint, a host's window) adds or updates automated tests with screenshots: rendered PNGs of reference pages. The HTML test pages live as fixtures next to the tests.
- The conformance suites (WPT, test262, html5lib, Acid) do not belong in every ticket. They come in their own tickets and are not part of every test run.
- Until `.huaibridge/autotest.json` exists, `dotnet test` is the way to run the tests.
- Never delete, skip or weaken a test to make a build pass.

## Architecture rules (from the plan)

- Every module is one abstraction project (the contract) plus one or more implementation projects. The abstraction projects are the boundaries of the work packages: a worker gets a contract and a test suite and does not need to know the whole engine.
- Contracts contain only the engine's own types. No type from a third-party library (AngleSharp, Jint, SkiaSharp, ...) appears in an interface, or the module is no longer swappable. Our own DOM (`ManagedWebEngine.Dom`) is the core; everything else docks onto it.
- Contracts between engine and host are asynchronous and serializable (message-capable), so a process boundary can be added later. This cannot be retrofitted.
- Coarse seams are easy (networking, parser: bytes in and DOM out, paint backend: display list in and pixels out, hosts, media backend). Fine seams are the hard ones, mainly JS to DOM (bindings) and DOM to style/layout. They are called millions of times per page: watch performance there.
- No Chromium as browser or fallback. Skia, ANGLE and Dawn are allowed as building blocks.
- Building blocks only under a permissive licence that is compatible with closed source (MIT, BSD, Apache; MPL-2.0 for libdatachannel). Check the licence in the block's own repo before integrating it. Do not use SIPSorcery (non-standard additional clause since May 2025).
- The renderer needs dynamic code generation (JS compiled to IL), so no Native AOT for the renderer, and a sandbox has to allow it.
- The engine is a UI-free library with two narrow edges: pixels out (onto a Skia surface), and in: input events, window size, navigation. Everything above that is the host's job.
- First hang ready-made building blocks behind the abstractions, then replace them module by module with our own.

## What not to do

- No start scripts, no manifests and no formats for HuAIBridge or its runner in the repo.
- No test data in the repo except the fixtures of the automated tests.
- Do not change `browser-engine-plan.md` as part of a code ticket.
- External PRs are not accepted for now.
