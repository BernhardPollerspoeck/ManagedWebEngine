# Acid3 (vendored)

The Third Acid Test, run by `tests/ManagedWebEngine.Conformance.Wpt --acid3` inside `tests/run-autotest.sh` (#1603).

- Upstream: http://acid3.acidtests.org/ (the test page is served there as the site's index), with its support files
  next to it. Downloaded 2027-01-01.
- `test.html`: the upstream index page, byte for byte. It loads no external URL (the URLs on `example.com`, `hixie.ch`
  and `damowmow.com` in it are only assigned to `href` attributes, never fetched), so nothing was rewritten.
- The support files: unchanged, byte for byte, under their upstream names.
- `server-headers.txt`: not from upstream. It names the content type (and for `support-a.png` the status 404) each file
  was served with upstream on 2027-01-01, for the WPT runner's local static server (`StaticFileServer`), which otherwise
  derives the type from the file name. Some files must come with a type their name does not tell (`empty.css` as HTML,
  `support-b.png` as HTML, `xhtml.1` to `xhtml.3` without an extension as XML): the subtests check that.
- `reference.html` links an icon on `http://example.invalid/`, a name that never resolves; the runner does not load the
  reference (Acid3's score is read from the page, not compared with pixels), so it stays unchanged.
- Licence: the Acid tests come with no licence file. They were published by the Web Standards Project (WaSP) and are
  maintained by Ian Hickson; http://www.acidtests.org/ states: "The tests remain available for historical purposes and
  for use by browser vendors." acid3.acidtests.org names no other terms, so it is vendored as Acid2 is.

`../.gitattributes` keeps every file byte for byte (no line-ending conversion).

## Files

| File | Content type (as upstream serves it) | Used by |
|---|---|---|
| `test.html` | `text/html; charset=utf-8` | the test page |
| `empty.css` | `text/html; charset=utf-8` (a style sheet of the wrong type must not apply) | the `<link>` of the page |
| `empty.html` | `text/html; charset=utf-8` | iframe `#selectors` (subtests 48 and 80), subtest 73 |
| `empty.png` | `image/png` | an iframe of the page's `<map>` |
| `empty.txt` | `text/plain; charset=utf-8` | an iframe of the page's `<map>` |
| `empty.xml` | `application/xml;charset=utf-8` | subtest 73 and following |
| `svg.xml` | `image/svg+xml` | the SVG subtests (69 to 79) |
| `font.svg` | `image/svg+xml` | the SVG font `svg.xml` uses |
| `font.ttf` | `application/x-truetype-font` | `@font-face` AcidAhemTest |
| `support-a.png` | `image/png`, status **404** | subtest 16 (`<object>` fallback) |
| `support-b.png` | `text/html; charset=utf-8` | subtest 16 |
| `support-c.png` | `image/png` | subtest 16 |
| `xhtml.1`, `xhtml.2`, `xhtml.3` | `text/xml` | the XHTML subtests (69 and following) |
| `reference.html`, `reference.png` | `text/html; charset=utf-8`, `image/png` | the reference rendering (not loaded by the runner) |

## How the runner reads it

The page runs its 100 subtests one by one on a 10 ms timer. The runner (`Acid3.cs`) loads `test.html` from the local
server in a headless engine without network, reads the page's own variables (`index`, `score`, `log`) until every
subtest ran or 90 s passed, and writes `N of 100` (`baseline-acid3.txt`, with `--update-baseline`), the subtests that
passed (`baseline-acid3-passed.txt`; `--gate` names every one that no longer passes) and the failed subtests with the
message the page logged for them (`acid3/results.tsv`, report.md). The final view goes to `screenshots/acid/acid3.png`.

### Time-dependent subtests

- Subtests that wait for their support files return "retry" and are run again every 10 ms, 500 times at most (5 s),
  before they fail with "timeout -- could be a networking issue": 69 (the SVG and XHTML documents) and 80 (the
  `#selectors` iframe's load). A slower machine could turn such a wait into a failure.
- Subtest 26 loops `new Date().valueOf() * 2.813435e-9 - 2412` times (about 2650 in 2027, more every year).
- A subtest that took more than 33 ms is logged as "passed, but took … ms"; this does not change the score.
- The run as a whole ends after 90 s; the subtests not reached by then count as not run.

Two runs on the same machine (2027-01-01) gave the same score and the same failed subtests.

## Current state

As of 2027-01-01 (#1603): **36 of 100** on Jint, in about 11 s. The failed subtests, grouped by the cause their
message points to (the basis of the follow-up tickets):

| Cause | Subtests | Message |
|---|---|---|
| Documents in iframes and objects: `contentDocument` of the support documents (`xhtml.1`–`3`, `svg.xml`, `empty.*`) is null, or they never load | 01, 02, 03, 06, 09, 11, 12, 13, 33–44, 46, 47, 69, 71, 72, 74–78 | "Cannot read properties of null (reading 'contentDocument')", "timeout -- could be a networking issue", "missing document for test", "contentDocument failed …" |
| HTTP and `<iframe>` handling | 14, 15 | "no <iframe> support" |
| The `<map>` line the page writes with `document.write()` (with its iframes, form and table) is not there | 16, 17, 29, 48, 50, 52, 55, 56, 63, 65, 79, 80 | "Cannot read property 'appendChild' of undefined", "… 'hasAttribute' of undefined", "… 'getAttribute' of null", "… (reading 'elements')", "… (reading '1')" |
| DOMImplementation: `createDocument`, `createDocumentType` | 08, 26, 73, 98 | "Property 'createDocument' of object is not a function", "Cannot read property 'createElement' of null" |
| DOM Traversal (NodeIterator/TreeWalker expectations) | 04, 05 | "expected 'undefined' but got '[object HTMLParagraphElement]'" |
| Name validation of `createElement`/`createElementNS` | 22, 23 | "no exception for createElement('di<v')" |
| DOMException constants | 25 | "exceptions don't have all the constants" |
| DOM Range / selection | 27 | "Cannot read properties of null (reading '0')" |
| DOM Events: `initUIEvent`, `click()` | 30, 31, 32 | "Property 'initUIEvent' of object is not a function", "Property 'click' of object is not a function" |
| HTML DOM of tables, forms, selects and meta | 49, 51, 54, 57, 58, 62 | "initially: tBodies", "Property 'insertRow' …", "expected 'HIDDEN' but got 'reset'", "Property 'add' …", "boxes: httpEquiv wrong" |
| CSS computed style: `white-space: pre-wrap` | 00 | "expected 'pre-wrap' but got 'undefined'" |

The messages per subtest are in `acid3/results.tsv` of every run.
