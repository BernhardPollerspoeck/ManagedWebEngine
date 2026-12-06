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

As of 2026-12-06 (#1332), the Acid2 step reports **7272 differing pixels** of 480000 (800×600); before #1332 it reported
288047. The engine's current rendering is `docs/images/acid2.png` (written by `tests/update-readme-images.sh`); the
reference is `reference.png`. The face's rows below are 12 px each, from y = 108 (scalp) to y = 276 (table) in the
800×600 rendering; the pixel counts are the differing pixels of that part.

| Part (as the test's comments name it) | Correct | What is wrong | Cause (CSS feature, engine area) |
|---|---|---|---|
| Page position: "Hello World!" and the face below it, the intro hidden above | yes | Before #1332 the page stayed at the top (the intro box, no face): 21575 px (288047 before, 266472 with only this fixed). | Fixed in #1332: the viewport scrolls to the URL's fragment once the document is parsed (`BrowsingContext.ScrollToFragment`, `src/Core/ManagedWebEngine.Core`). |
| Canvas: the white page around the face | yes | Before #1332 the engine's rendering of `reference.html` was transparent below its content (y > 276), so 259200 px (rows 276–599) differed from the white test page. | Fixed in #1332: the root element's background colour paints the whole canvas (CSS Backgrounds 3, §2.11.2; `PaintPhase`, `src/Rendering/ManagedWebEngine.Layout/Paint`). Still missing: the propagation of the body's background to the canvas when the root has none, and the root's background images on the canvas (no effect on Acid2). |
| Scalp (line 1): fixed positioning, min/max height and width | yes | | |
| Top-line extras (`p.bad`, `p + p`, `p + table + p`): HTML parsing, `+` combinator, stacking order | yes | Nothing of them shows, as it should. | |
| Second line: attribute selectors, float in an absolutely positioned block | yes | | |
| Forehead (line 3): width and overflow, class selector traps | yes | | |
| Eyes (lines 4–5): `<object>` fallback, paint order, fixed backgrounds | **no** (5520 px, x 108–371) | The innermost `<object>` (the eyes PNG) is not shown as an image: its fallback text "ERROR" is laid out instead, so the object's box (black right border, padding, fixed background) sits right of the face on the red `.eyes` background (x 216–372), and the eyes area shows the checker of `#eyes-b`'s fixed 2×2 background without the object's background offset by 1px over it. | `<object>` is not implemented: no loading of its `data`, no image or nested document, no fallback chain (`data:application/x-unknown` and the `/404/` page must fall back, the PNG must render as a replaced element). New element support in `src/Rendering/ManagedWebEngine.Layout` (`BoxTreeBuilder`) and Core's resource loading (`BrowsingContext`). |
| Nose (lines 6–9): auto margins, min/max-height, `:hover`, `:before`/`:after` border triangles | **no** (576 px at x 144–167, y 180–204; 24 px seams) | The red 2em square in the nose shows instead of the black diamond: the `:before` and `:after` boxes with their border triangles are not generated. Separately, 24 grey anti-aliased pixels on the diagonal where the nose's black left and right borders meet its black bottom border (x 72–83 and 228–239, y 204–215). | The CSS 2.1 single-colon pseudo-element syntax `:before`/`:after` is not recognised (an isolated check: `.a::before` gets its box, `.b:before` does not); selector parsing/matching in `src/Css/ManagedWebEngine.Css.AngleSharp`. The seams: each border side is painted as its own anti-aliased shape, so two sides of the same colour leave a seam at their corner join (border painting, `src/Rendering/ManagedWebEngine.Paint.Skia`). |
| Between lines 9 and 10: margin collapsing with `float` and `clear` (`.empty`) | yes | | |
| Smile (lines 10–11): containing block for absolute positioning, backgrounds behind borders, inherited `float`, nested floats, negative heights | yes | | |
| Chin (line 12): `line-height`, fixed background | **no** (1152 px, x 108–203, y 240–251) | The chin's yellow is missing (white between its black side borders). | The `background` shorthand of `.chin` is dropped: it carries comments inside the value (`... no-repeat fixed /* shouldn't be visible ... */;`); an isolated check shows the same declaration without the comments works. CSS value parsing with comments in `src/Css/ManagedWebEngine.Css.AngleSharp` (on AngleSharp.Css). |
| Parser (line 13): cascade and CSS parser error handling | yes | | |
| Table (line 14): `display: table`, anonymous table cells | yes | | |
| Image height test: inline alignment in table cells (should not show) | yes | Nothing shows, as it should. | |

Follow-up order by pixel effect: `<object>` (5520), the chin's `background` with comments (1152), single-colon
`:before`/`:after` (576), the border corner seams (24).
