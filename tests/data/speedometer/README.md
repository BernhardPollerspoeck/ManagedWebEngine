# Speedometer 3 (vendored subset)

The browser benchmark [Speedometer](https://github.com/WebKit/Speedometer), version 3.1, run by
`tests/ManagedWebEngine.Benchmarks.Speedometer` (in the nightly run: `tests/run-autotest.sh --speedometer`).

- Upstream: https://github.com/WebKit/Speedometer, branch `release/3.1`.
- Commit: `1386415be8fef2f6b6bbdbe1828872471c5d802a` (2025-03-11).
- Selection: only what a run of the default workloads loads, unchanged and at the upstream paths:
  - `index.html`, `LICENSE`, and of `resources/` the runner (`*.mjs`, `main.css`, the PNG images) and `warmup/`;
  - the built output of the 20 default workloads (every suite of `resources/tests.mjs` without `disabled: true`):
    `dist/` of `todomvc/vanilla-examples/` javascript-es5, javascript-es6-webpack-complex, javascript-web-components,
    `dist/` of `todomvc/architecture-examples/` react-complex, react-redux, backbone, angular-complex, vue, jquery,
    preact-complex, svelte-complex, lit-complex, `dist/` of `newssite/news-next`, `newssite/news-nuxt`, `editors`,
    `charts`, `react-stockcharts/build` and `perf.webkit.org/public`.
  - Left out: the workloads' sources and build setups, the 12 disabled suites, `suites-experimental`, tests and tooling,
    and the source maps (`*.map`). About 18 MB, 313 files.
- Licence check: Speedometer itself is BSD-2-Clause (Apple, Google, Mozilla, Microsoft; `LICENSE`), so is
  `perf.webkit.org`. The bundled workload frameworks are MIT (TodoMVC, React, Redux, Backbone, Underscore, Angular,
  zone.js, Vue, jQuery, Preact, Svelte, Next.js, Nuxt, CodeMirror, TipTap and ProseMirror, Chart.js, react-stockcharts),
  BSD-3-Clause (Lit), ISC (Observable Plot, D3), Apache-2.0 (RxJS) and 0BSD (tslib); the TodoMVC style sheet
  `todomvc-app-css` is CC-BY-4.0. The licence comments the bundles keep are in place (e.g. `*.LICENSE.txt`,
  `3rdpartylicenses.txt`). No copyleft licence (searched for GPL, LGPL and MPL). Test data only, never shipped.
- Line endings are kept as upstream (`.gitattributes`: `-text`).

## Update

1. `git clone -b release/3.1 https://github.com/WebKit/Speedometer` (or a newer release branch) outside the repository.
2. Copy the files listed above from the new commit over this folder (remove it first), then
   `find tests/data/speedometer -name '*.map' -delete`. If `resources/tests.mjs` enables other suites, copy their
   built folders (the folder of the suite's `url`).
3. Run `dotnet run --project tests/ManagedWebEngine.Benchmarks.Speedometer -c Release -- tests/data/speedometer artifacts/speedometer`:
   a missing file shows as a failed workload in Chromium.
4. Update the commit and date here, the row in `THIRD-PARTY-NOTICES.md`, and the version in the program's report text.
