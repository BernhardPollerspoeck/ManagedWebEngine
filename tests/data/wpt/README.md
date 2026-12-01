# web-platform-tests reftests (vendored subset)

The reftests of [web-platform-tests](https://github.com/web-platform-tests/wpt) that need no JavaScript, run by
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
- Left out: tests that need JavaScript (testharness.js tests and reftests with a script in the page or a reference;
  listed in `needs-javascript.txt`, counted in the report); `-print`, `-manual` and `-crash` tests and paged-media
  tests; tentative tests (`tentative` in the file name or a `tentative/` folder: behaviour not specified yet);
  `.sub.` tests (they need the WPT server's template substitution such as `{{host}}` or `?pipe=`, which the runner's
  static server does not do); and every other WPT directory. A tentative file can still be here as the reference of a
  test that is not tentative. The runner skips `.sub.` and tentative pages as well, should one be vendored again.
- License: BSD 3-Clause, see `LICENSE.md` (copied unchanged from the upstream repository). The Ahem font is in the
  public domain (see `fonts/` upstream).

`.gitattributes` keeps every file byte for byte (no line-ending conversion).

To update: check out the new commit, rerun the selection above over the same directories, replace this folder, update
the commit here and `tests/ManagedWebEngine.Conformance.Wpt/baseline.txt`.
