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

## Current state

As of 2026-12-21 (#1483), the Acid2 step reports **passed**: 0 differing pixels of 480000 (800×600); before #1483 it
reported 7272, before #1332 288047. The engine's current rendering is `docs/images/acid2.png` (written by
`tests/update-readme-images.sh`); the reference is `reference.png`. The face's rows below are 12 px each, from y = 108
(scalp) to y = 276 (table) in the 800×600 rendering.

| Part (as the test's comments name it) | Correct | What is wrong | Cause (CSS feature, engine area) |
|---|---|---|---|
| Page position: "Hello World!" and the face below it, the intro hidden above | yes | | Fixed in #1332: the viewport scrolls to the URL's fragment once the document is parsed (`BrowsingContext.ScrollToFragment`). |
| Canvas: the white page around the face | yes | | Fixed in #1332: the root element's background colour paints the whole canvas. Still missing: the propagation of the body's background to the canvas when the root has none, and the root's background images on the canvas (no effect on Acid2). |
| Scalp (line 1): fixed positioning, min/max height and width | yes | | |
| Top-line extras (`p.bad`, `p + p`, `p + table + p`): HTML parsing, `+` combinator, stacking order | yes | Nothing of them shows, as it should. | |
| Second line: attribute selectors, float in an absolutely positioned block | yes | | |
| Forehead (line 3): width and overflow, class selector traps | yes | | |
| Eyes (lines 4–5): `<object>` fallback, paint order, fixed backgrounds | yes | | Fixed in #1483: `<object>` (its `data` loaded, shown as an image or a nested document, else its fallback content; Core's `BrowsingContext.LoadObjectAsync`, `BoxTreeBuilder`); the shrink-to-fit width of `.eyes` (a float sits beside a following block at max-content only when that block avoids floats, `BlockFormattingContext`); a replaced image's background and border painted once around its border box, no longer a second time around its content box (`PaintPhase.PaintImage`: the innermost object's right border showed twice); images premultiplied by their alpha rounded down, as the reference (`SkiaImageDecoder`: the eyes' anti-aliased edge was one level too bright). |
| Nose (lines 6–9): auto margins, min/max-height, `:hover`, `:before`/`:after` border triangles | yes | | Fixed in #1483: single-colon `:before`/`:after` (`SelectorMapper`); same-colour border sides drawn as one shape, so their anti-aliased corner joins leave no seam, and, for a border on whole pixels, the joins of two painted colours drawn crisp (as Chrome draws them), a pixel on a diagonal join taking the colour of the side above it, as the reference (`BorderPainter`). |
| Between lines 9 and 10: margin collapsing with `float` and `clear` (`.empty`) | yes | | |
| Smile (lines 10–11): containing block for absolute positioning, backgrounds behind borders, inherited `float`, nested floats, negative heights | yes | | |
| Chin (line 12): `line-height`, fixed background | yes | | Fixed in #1483: comments inside the `background` shorthand's value (`BackgroundDeclarationFactory`). |
| Parser (line 13): cascade and CSS parser error handling | yes | | |
| Table (line 14): `display: table`, anonymous table cells | yes | | |
| Image height test: inline alignment in table cells (should not show) | yes | Nothing shows, as it should. | |
