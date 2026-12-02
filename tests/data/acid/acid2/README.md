# Acid2 (vendored)

The Second Acid Test, run by `tests/ManagedWebEngine.Conformance.Wpt --acid2` inside `tests/run-autotest.sh`.

- Upstream: http://acid2.acidtests.org/ (the test page is served there as the site's index, opened as
  `http://acid2.acidtests.org/#top`), with `reference.html` and `reference.png` next to it. Downloaded 2026-12-02.
- `test.html`: the upstream index page, byte for byte, with one change: the nested `<object>` that must fail to load
  pointed to `http://www.damowmow.com/404/` (an external URL that answers 404); here it is `/404/`, which the runner's
  local server answers with 404 as well, so the run needs no network.
- `reference.html`, `reference.png`: unchanged.
- The test is opened as `test.html#top`; the reference page as `reference.html`. Both are served by the WPT runner's
  local static server (`StaticFileServer`) from this folder.
- Licence: the Acid tests come with no licence file. They were published by the Web Standards Project (WaSP) and are
  maintained by Ian Hickson; http://www.acidtests.org/ states: "The tests remain available for historical purposes and
  for use by browser vendors."

`../.gitattributes` keeps every file byte for byte (no line-ending conversion).
