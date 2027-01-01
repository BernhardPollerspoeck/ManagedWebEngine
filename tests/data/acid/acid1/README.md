# Acid1 (vendored)

The First Acid Test, test 5526c of the W3C CSS1 Test Suite ("display/box/float/clear test"), run by
`tests/ManagedWebEngine.Conformance.Wpt --acid1` inside `tests/run-autotest.sh` (#1602).

- Upstream: https://www.w3.org/Style/CSS/Test/CSS1/current/test5526c.htm (the test page, last modified on the server
  2007-03-02, its style sheet "last modified: 1 Dec 98") and https://www.w3.org/Style/CSS/Test/CSS1/current/sec5526c.gif
  (the reference rendering the test page links to, 531×501). The test's cover page is
  https://www.w3.org/Style/CSS/Test/CSS1/current/sec5526c.htm. Downloaded 2027-01-01.
- `test5526c.htm`, `sec5526c.gif`: unchanged, byte for byte, under their upstream names (the test links
  `sec5526c.gif` as its "reference rendering"). The test loads nothing else, so the run needs no network (its links to
  `sec5526c.htm` are never followed).
- `reference.html`: not upstream, written for the pixel comparison. The GIF is a screenshot of a browser window of 1998:
  72 px of window chrome above and a 6 px frame at the left; its viewport starts at (6, 72) and is 525×429 px. The page
  shows the GIF moved by (−6, −72), so that viewport lands on the page's origin, on the test's blue canvas
  (`html { background-color: blue }`) that fills the rest of the 800×600 viewport.
- The test is opened as `test5526c.htm`, the reference as `reference.html`. Both are served by the WPT runner's local
  static server (`StaticFileServer`) from this folder.
- The WPT copy of the test is `css/CSS2/css1/c5526c-display-000.xht`, a visual test without a reference; it is not used
  here.
- Licence: the CSS1 Test Suite (a joint effort of W3C, NIST and Case Western Reserve University) carries no licence
  statement of its own, and W3C's licences for test suites of 2008 do not apply to suites published before them until
  they are updated (https://www.w3.org/copyright/test-suites-licenses/, "How does this affect test suites published
  prior to this policy?"). W3C's intellectual rights notice states: "Unless otherwise stated, documents on the W3C site
  are published under the W3C document license" (https://www.w3.org/copyright/intellectual-rights/), which allows
  copying and distributing them unmodified for any purpose with a link to the original; that is how they are kept here.
  Copyright of the CSS1 Test Suite's authors and W3C; the document licence: https://www.w3.org/copyright/document-license-2023/

`../.gitattributes` keeps every file byte for byte (no line-ending conversion).

## Current state

As of 2027-01-01 (#1602), the Acid1 step reports **failed (23887 differing pixels)** of 480000 (800×600). The engine's
rendering is `screenshots/acid/acid1-test.png` of a run, the reference `screenshots/acid/acid1-reference.png` (the GIF
on `reference.html`). The layout of every box is right; what differs comes from three causes, none of them a CSS1
layout error:

| Part | Correct | What is wrong | Cause (CSS feature, engine area) |
|---|---|---|---|
| Canvas, `body` and its border, the `dl` with its padding | yes | | |
| `dt` "toggle" (red, floated left, `width: 10.638%`) | yes, but its right edge | Its right edge (x = 99, 300 rows) is one colour level off: (203, 0, 0) instead of (204, 0, 0). | 10.638 % of 470 px is 49.9986 px, not 50 px; the engine paints boxes at sub-pixel positions with anti-aliased edges, the browser of the reference at whole pixels. Larger cause, not fixed here: snapping painted box edges to device pixels changes every rendering (`Paint`, `PaintPhase`). |
| `dd` (floated right) and its `li` floats "the way", `#bar`, "i grow old", `#baz` "pluot?" | yes, but three edges | `#bar`'s right edge (x = 384) and the left and right borders of "i grow old" (x = 394, 399, 469, 474) are a few colour levels off. | The same: `#bar`'s `width: 41.17%` of 340 px is 139.978 px, so it and the float after it sit 0.022 px off whole pixels. Together about 1600 pixels that differ by at most 8 levels. |
| `blockquote` "bar maids," and `h1` "sing to me, erbarme dich" (floats with asymmetric borders, `font-size`, `font-weight`) | yes | Their boxes are right; their text breaks otherwise. | Fonts: the test asks for `Verdana, sans-serif`; the runner renders with the embedded fonts (Noto Sans), narrower than the reference's Verdana, so "bar maids," and "i grow old" fit on one line and the glyphs differ everywhere. The test itself excludes font rasterization. |
| Radio buttons of "bang" and "whimper" (inline `form`, `line-height: 1.9`) | yes | Their look differs. | Form widgets: the engine's own radio buttons, not those of 1998; the test excludes form widgets. |
| The paragraph below (`clear: both`) | yes | Its text and its height differ: five lines instead of six, so the body ends at y = 404 instead of 417. | Fonts, as above; and the GIF shows an older wording of the paragraph ("report any errors …" instead of "return to the parent page"), with links in other colours. |

So Acid1 cannot pass pixel for pixel against this reference: fonts, form widgets and the paragraph's wording differ by
design. The differing pixel count shows whether the layout moves; a layout regression adds whole box areas to it.
