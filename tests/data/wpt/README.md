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
  `IndexedDB/resources/`. Left out as above: tentative and `.sub.` pages. Its `.any.js` and `.window.js` tests came with
  #1249 (below). Their pages run in the nightly run of every page (`--wpt-testharness-all`), not in the default one.
- Script tests (#1249), at the same commit: the `.any.js` and `.window.js` tests of `dom/nodes`, `dom/events`, `html/dom`,
  `IndexedDB`, `url`, `encoding`, `WebCryptoAPI`, `html/webappapis/structured-clone` and `webmessaging/broadcastchannel`
  that have a window variant (every `.window.js`; an `.any.js` without `// META: global=` or with `window` or `default`
  in it), the scripts their `// META: script=` lines name (recursively through their META lines, also outside the
  directories, e.g. `/common/`, `/storage/buckets/resources/`), and all files of the `resources/` folders of `url`,
  `encoding`, `WebCryptoAPI`, `html/webappapis/structured-clone` and `webmessaging/broadcastchannel` except the WPT
  server's Python handlers. Left out as above: tentative and `.sub.` tests and `crashtests/`. Not vendored:
  `/resources/WebIDLParser.js`, which is only an alias of the WPT server (the `idlharness.any.js` tests that name it fail).
  The runner's static server generates the page wptserve generates for them (`<name>.any.html`, `<name>.window.html`:
  testharness.js, testharnessreport.js, the META scripts, title and timeout, the test script), one page per
  `// META: variant=`. Only the `dom/events` ones run in the default run; all run in the nightly run of every page.
- `resources/testharnessreport.js` is NOT upstream's: it is our own hook, which writes the harness status and every
  subtest result to the console as one line (`wpt-testharness-result {json}`), and each finished subtest at once
  (`wpt-testharness-subtest {json}`), for the runner. Keep it when updating.
- The runner's reftest run takes the reftests of `css/`, of the JavaScript directories and of `html/canvas/`; its testharness run takes
  every testharness.js page that is no reftest and the generated window pages of the `.any.js` and `.window.js` tests.
- Left out: the `.worker.js` tests and the worker variants of the `.any.js` tests (an `.any.js` test whose globals have
  no window is left out whole); with the tentative, `.sub.` and crashtest script tests of the directories above they are
  listed in `needs-javascript.txt` and counted in the report; `-print`, `-manual` and `-crash` tests and paged-media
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
