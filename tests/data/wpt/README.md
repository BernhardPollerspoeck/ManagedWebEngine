# web-platform-tests (vendored subset)

Reftests and testharness.js tests of [web-platform-tests](https://github.com/web-platform-tests/wpt), run by
`tests/ManagedWebEngine.Conformance.Wpt` inside `tests/run-autotest.sh`.

- Upstream: https://github.com/web-platform-tests/wpt
- Commit: `b6236071138fb49388597e12e1cbe5352bcd3e0e` (2026-12-01).
- Directories: `css/CSS2/` (normal-flow, margin-padding-clear, box-display, floats, floats-clear, positioning, zindex,
  borders, backgrounds, colors, fonts, text, linebox, tables, visuren, visudet), `css/css-flexbox`, `css/css-grid`,
  `css/css-backgrounds`, `css/css-values`, `css/css-text-decor`.
- Copied, unchanged and at their upstream paths: every reftest of these directories (a page with `<link rel=match>` or
  `<link rel=mismatch>`) whose page and whole reference chain contain no `<script>` and no testharness.js, its
  references, and the files they use (style sheets, images, fonts found in `href`, `src`, `url()` and `@import`,
  also outside the directories, e.g. `css/support/`, `images/`), plus `fonts/Ahem.ttf` and `fonts/ahem.css`.
- JavaScript (#1178), at the same commit: every test that the first selection left out because it needs JavaScript
  (testharness.js tests and reftests with a script in the page or a reference chain of the directories above), and
  the JavaScript directories `dom/nodes`, `dom/events` and `html/dom` (only these): their testharness.js tests and
  reftests and all their non-test files (support pages and scripts the tests load from script). With them the files the
  pages, references and style sheets name in `src`, `href`, `data`, `url()` and `@import`, recursively, also outside the
  directories (e.g. `/common/`, `/resources/`), and `resources/testharness.js`.
- Canvas (#1200), at the same commit: the testharness.js tests and reftests of `html/canvas/element/` in `compositing`,
  `conformance-requirements`, `drawing-images-to-the-canvas`, `drawing-rectangles-to-the-canvas`,
  `fill-and-stroke-styles`, `line-styles`, `path-objects`, `pixel-manipulation`, `shadows`, `text`, `the-canvas-state`
  and `transformations` (only these: the other folders test WebGL, filters, layers, video, wide gamut or HDR, out of
  scope), with `html/canvas/resources/` and the files they name, recursively (images in `/images/`, fonts in `/fonts/`).
  Left out as above: tentative, `.sub.`, `-manual` and the `.worker.js` tests. Their testharness.js pages run in the
  nightly run of every page (`--wpt-testharness-all`), not in the default one.
- IndexedDB (#1196), at the same commit: the testharness.js pages of `IndexedDB/` (`.html` and `.htm`) and all of
  `IndexedDB/resources/`. Left out as above: tentative and `.sub.` pages, and the `.any.js`, `.window.js` and `.worker.js`
  tests, which are nearly all of the directory (listed in `needs-javascript.txt`). Their pages run in the nightly run
  of every page (`--wpt-testharness-all`), not in the default one.
- Shadow DOM (#1243), at the same commit: `shadow-dom/` and `css/css-shadow/` (the CSS Scoping tests, which upstream
  moved from `css/css-scoping/` to `css/css-shadow/` in January 2026 with the spec; `css/css-scoping/` no longer exists
  at this commit). Their testharness.js tests and reftests with their references, and all their non-test files
  (`resources/` and `support/` folders, helper scripts, `WEB_FEATURES.yml`), with the files they name in `src`, `href`,
  `data`, `url()`, `@import` and script imports, recursively, also outside the directories (`css/reference/green.html`;
  the others, e.g. `/resources/testdriver.js`, `/html/resources/common.js`, were here already). Left out as above:
  tentative (among them `shadow-dom/declarative/tentative/`, `shadow-dom/reference-target/tentative/` and
  `shadow-dom/focus-navigation/tentative/`), `.sub.`, `-manual` and `-crash` tests and `shadow-dom/crashtests/`;
  `META.yml` and READMEs. The directories have no `.any.js`, `.window.js` or `.worker.js` tests. Not upstream either,
  so missing here: `/resources/WebIDLParser.js` (served by the WPT server, used by `css/css-shadow/idlharness.html`) and
  `shadow-dom/focus/resources/shadow-dom.js` (a wrong path in `shadow-dom/focus/focus-method-with-delegatesFocus.html`).
  Many `shadow-dom/` pages need `testdriver.js` (user input) to pass.
- `resources/testharnessreport.js` is NOT upstream's: it is our own hook, which writes the harness status and every
  subtest result to the console as one line (`wpt-testharness-result {json}`), and each finished subtest at once
  (`wpt-testharness-subtest {json}`), for the runner. Keep it when updating.
- The runner's reftest run takes the reftests of `css/` (so also `css/css-shadow/`), of the JavaScript directories, of
  `html/canvas/` and of `shadow-dom/`; its testharness run takes
  every testharness.js page that is no reftest.
- Left out: the `.any.js`, `.window.js` and `.worker.js` tests of the JavaScript directories (they need the WPT
  server's generated wrapper pages; listed in `needs-javascript.txt`, counted in the report); `-print`, `-manual` and `-crash` tests and paged-media
  tests; tentative tests (`tentative` in the file name or a `tentative/` folder: behaviour not specified yet);
  `.sub.` tests (they need the WPT server's template substitution such as `{{host}}` or `?pipe=`, which the runner's
  static server does not do); and every other WPT directory. A tentative file can still be here as the reference of a
  test that is not tentative. The runner skips `.sub.` and tentative pages as well, should one be vendored again.
- License: BSD 3-Clause, see `LICENSE.md` (copied unchanged from the upstream repository). The Ahem font is in the
  public domain (see `fonts/` upstream).

`.gitattributes` keeps every file byte for byte (no line-ending conversion).

To update: check out the new commit, rerun the selection above over the same directories, replace this folder (keeping
our `resources/testharnessreport.js`), update the commit here, `needs-javascript.txt` and the baselines in
`tests/ManagedWebEngine.Conformance.Wpt/` (`baseline.txt`, `baseline-testharness.txt`, `baseline-testharness-all.txt`).
