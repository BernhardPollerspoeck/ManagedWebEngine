# web-platform-tests (vendored subset)

Reftests and testharness.js tests of [web-platform-tests](https://github.com/web-platform-tests/wpt), run by
`tests/ManagedWebEngine.Conformance.Wpt` inside `tests/run-autotest.sh`.

The current testharness.js numbers per folder (first and second level, below `html/semantics` the third, e.g. `dom`,
`css/cssom`, `html/semantics/forms`, `webaudio`, `webcodecs`, `streams`) are in the table per folder of the section
"WPT testharness" of `report.md` of the nightly run of every page (`tests/run-autotest.sh --wpt-testharness-all`, #1608),
and each passed subtest in `tests/ManagedWebEngine.Conformance.Wpt/baseline-testharness-all-passed.txt`. The numbers
below were measured when the pages were vendored (or in the ticket named there) and are not kept up to date.

- Upstream: https://github.com/web-platform-tests/wpt
- Commit: `b6236071138fb49388597e12e1cbe5352bcd3e0e` (2026-12-01).
- Directories: `css/CSS2/` (normal-flow, margin-padding-clear, box-display, floats, floats-clear, positioning, zindex,
  borders, backgrounds, colors, fonts, text, linebox, tables, visuren, visudet), `css/css-flexbox`, `css/css-grid`,
  `css/css-backgrounds`, `css/css-values`, `css/css-text-decor`, `css/css-nesting`, `css/css-conditional/container-queries`,
  (#1237, same commit) `css/css-lists`, `css/css-content`,
  `css/css-masking` (#1239, with its SVG reftests and testharness.js pages; the runner takes only `.html`, `.htm`, `.xht`
  and `.xhtml` pages), `css/css-transforms` (#1240), and `css/css-multicol` (#1241, same commit).
- Copied, unchanged and at their upstream paths: every reftest of these directories (a page with `<link rel=match>` or
  `<link rel=mismatch>`) whose page and whole reference chain contain no `<script>` and no testharness.js, its
  references, and the files they use (style sheets, images, fonts found in `href`, `src`, `url()` and `@import`,
  also outside the directories, e.g. `css/support/`, `images/`, `media/`), plus `fonts/Ahem.ttf` and `fonts/ahem.css`.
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
- 3D transforms (#1240), at the same commit: `css/css-transforms` (recursively), selected as the first rule above (its
  reftests without scripts, their references and the files they use; the files they use outside the directory were
  vendored already). Left out as above, and `css-transform-inherit-rotate.html`, whose only match link sits in a comment
  and names a reference that does not exist upstream.
- IndexedDB (#1196), at the same commit: the testharness.js pages of `IndexedDB/` (`.html` and `.htm`) and all of
  `IndexedDB/resources/`. Left out as above: tentative and `.sub.` pages. Its `.any.js` and `.window.js` tests came with
  #1249 (below). Their pages run in the nightly run of every page (`--wpt-testharness-all`), not in the default one.
- Media Source Extensions (#1205), at the same commit: a subset of `media-source/`, the API pages that need no playback
  through a codec of their own (`URL-createObjectURL*.html`, `mediasource-is-type-supported.html`, `mediasource-closed.html`,
  `mediasource-addsourcebuffer.html`, `mediasource-sourcebufferlist.html`, `mediasource-removesourcebuffer.html`,
  `mediasource-duration-boundaryconditions.html`, `mediasource-endofstream-invaliderror.html`, `mediasource-detach.html`,
  `mediasource-multiple-attach.html`, `mediasource-sourcebuffer-mode.html`, `mediasource-attach-stops-delaying-load-event.html`,
  `SourceBuffer-abort*.html`), with `mediasource-util.js` and the two media files it names (`mp4/test.mp4`,
  `webm/test.webm`). Their 18 pages run in the nightly run of every page (`--wpt-testharness-all`), not in the default one.
- Encrypted Media Extensions (#1206), at the same commit: the Clear Key pages of `encrypted-media/` that play no encrypted
  media file (the `clearkey-*.https.html` pages without `playback` in the name, except `clearkey-mp4-reset-src-after-setmediakeys`,
  `-setmediakeys-again-after-playback`, `-setmediakeys-again-after-resetting-src`, `-waiting-for-a-key` and `-unique-origin`),
  the scripts of `encrypted-media/scripts/` they load, all of `encrypted-media/util/` and `encrypted-media/content/content-metadata.js`.
  Left out: the playback pages and the media files of `encrypted-media/content/`, the persistent-license `resources/` pages
  (persistent sessions are out of scope) and `clearkey-sharedarraybuffer.https.window.js`. Their pages run in the nightly
  run of every page (`--wpt-testharness-all`), not in the default one.
- Selectors (#1234), at the same commit: all of `css/selectors/` (its reftests, testharness.js tests and support files),
  with the files they name outside it (`/common/media.js`, `/css/reference/pass_if_pass_below.html`,
  `/css/support/query-testcommon.js`, `/resources/accesskey.js`, and the helper scripts
  `/html/interaction/focus/the-autofocus-attribute/resources/utils.js` and `/html/semantics/interestfor/resources/invoker-utils.js`).
  Left out as above: tentative, `.sub.`, `-manual`, `-print` and `-crash` files. Its reftests run in every autotest run, its
  testharness.js pages in the nightly run of every page (`--wpt-testharness-all`).
- Details and pointer-events (#1235), at the same commit: the testharness.js tests and reftests of
  `html/semantics/interactive-elements/the-details-element/` with their `support/` folder and the script they load,
  `html/semantics/popovers/resources/toggle-event-source-test.js`, and the pointer-events reftests of `css/css-ui/`
  (`pointer-events-no-scrollbars-001`, `-002` and their reference; they need no testdriver). Left out as above: tentative
  and `-crash` tests. The tests that drive input with testdriver (`details-keyboard-activation`, `details-toggle-source`)
  are vendored but cannot pass without its automation. The reftests run in every run (`html/semantics` is one of the
  runner's reftest directories), the testharness.js pages in the nightly run of every page (`--wpt-testharness-all`).
- Dialog, popovers and inert (#1236), at the same commit: `html/semantics/interactive-elements/the-dialog-element`,
  `html/semantics/popovers` and `inert`, their testharness.js tests and reftests and all their non-test files, with the
  files they name in `src`, `href`, `data`, `url()` and `@import`, recursively, also outside the directories (e.g.
  `/compat/green-ref.html`, `/editing/include/editor-test-utils.js`). Left out as above: tentative, `.sub.`, `-manual`,
  `-crash` and `-print` tests. Their reftests run in the reftest run, their testharness.js pages in the nightly run of
  every page (`--wpt-testharness-all`).
- Filter effects and compositing (#1238), at the same commit: `css/filter-effects` and `css/compositing`, selected as
  the CSS directories above (script-free reftests, their references and the files they use, e.g. `css/reference/`,
  `images/`) and as in the JavaScript selection (their testharness.js tests and reftests with a script, and the files
  these name, e.g. `/common/`, `css/support/*.js`). Left out as above: tentative and `-crash` tests (also the
  `crashtests/` folders), and `idlharness.any.js` (listed in `needs-javascript.txt`); also the two `.svg` reftests,
  which the runner does not take. Filters that point at an SVG `<filter>` with `url()` are out of scope in the engine:
  those tests are here but expected to fail.
- Multi-column layout (#1241), at the same commit: `css/css-multicol`, selected as `css/filter-effects` above (its
  reftests, also those in `table/`, with their reference chains, its testharness.js tests in `parsing/`, `animation/` and
  the top folder, all of `support/`, and the files they name in `href`, `src`, `url()` and `@import`, recursively). The
  files they name outside it were here already (`css/reference/`, `css/support/*-testcommon.js`,
  `/resources/check-layout-th.js`, `fonts/ahem.css`). Left out as above: tentative (with the tentative reference
  `reference/subpixel-column-rule-width-ref.tentative.html`), `-crash` and `-print` tests with their references, the
  `crashtests/` folder, the paged-media test `moz-multicol3-column-balancing-break-inside-avoid-1` (`flags: paged`,
  `@page`), the unused `multicol-red.png`, `META.yml` and `WEB_FEATURES.yml`. The directory has no `.sub.`, `-manual`,
  `.any.js` or `.window.js` tests. `invalid.jpg`, which `multicol-on-broken-image-alt-text.html` names, is missing on
  purpose (a broken image). Its reftests run in every run, its testharness.js pages in the nightly run of every page
  (`--wpt-testharness-all`).
- Nesting and container queries (#1242), at the same commit: every file of `css/css-nesting/` and
  `css/css-conditional/container-queries/` (reftests, testharness.js pages, their references and support files), left out
  as above (tentative, `.sub.`, `-manual`, `-print`, `-crash` and the `crashtests/` folders), with the files they name
  outside these directories, recursively (e.g. `/css/css-transitions/support/helper.js`, `/media/white.webm`).
  `/resources/WebIDLParser.js`, which some pages name, does not exist upstream at this commit.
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
  The CSS Shadow Parts tests (#1306, `::part()` and `exportparts`), which upstream moved from `css/css-shadow-parts/` to
  `css/css-shadow/part/` (`css/css-shadow-parts/` no longer exists at this commit), came with this selection already: all
  of `css/css-shadow/part/` upstream is here except its `META.yml`.
- Custom elements (#1244), at the same commit: `custom-elements/` with all its testharness.js pages, reftests and
  non-test files, and the files they name outside it (`/common/gc.js`, `/common/object-association.js`,
  `/html/semantics/forms/form-submission-0/resources/targetted-form.js`, `/images/green-2x2.png`). Left out as above:
  tentative, `-crash` and `-print` pages, and the `.window.js` tests (listed in `needs-javascript.txt`). Their pages run
  in the nightly run of every page (`--wpt-testharness-all`), not in the default one.
- Observers (#1245), at the same commit: all of `intersection-observer/` and `resize-observer/` (testharness.js pages,
  reftests and every support file, `v2/` included), with `css/cssom-view/support/scroll-behavior.js`, which a test loads
  (the other files they name were here already). Left out as above: the `.sub.` pages and support pages (cross-origin
  iframes need the WPT server), the `-crash` tests and the two `idlharness.window.js` tests (listed in
  `needs-javascript.txt`). Their testharness.js pages run in the nightly run of every page (`--wpt-testharness-all`), their
  three reftests (`resize-observer/`) in the reftest run.
- WebCryptoAPI (#1246), at the same commit: the directory has no runnable `.html` page (its only page,
  `secure_context/crypto-subtle-secure-context-available.https.sub.html`, is a `.sub.` page and left out as above), so
  nothing of it is copied; its `.any.js` and `.window.js` tests, all of the directory's tests, came with
  #1249 (below).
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
- Inline SVG (#1267), at the same commit: the reftests of `svg/painting/` and `svg/struct/` (recursively) that are HTML
  pages (`.html`, `.htm`; not the `.svg` and `.xhtml` tests) with inline SVG (`<svg` in the page) and whose page and
  whole reference chain contain no `<script>` and no testharness.js, with their references and the files they use (in
  `href`, `src`, `xlink:href`, `url()` and `@import`, recursively, e.g. the SVG and HTML resources in
  `svg/struct/reftests/support/`). Left out as
  above: tentative, `.sub.`, `-manual`, `-print` and `-crash` tests.
- Web APIs (#1247), at the same commit: `html/webappapis/structured-clone`, `webmessaging/broadcastchannel` and
  `eventsource`, their testharness.js pages, `.any.js` and `.window.js` tests and support files (`resources/` folders
  without the WPT server's Python handlers), with `/service-workers/service-worker/resources/test-helpers.sub.js`, which
  three broadcastchannel pages load. Left out as above: tentative (`cross-partition.https.tentative.html`) and `-crash`
  tests (`structured-clone-detached-window-crash.html`), `META.yml` and READMEs, `eventsource/shared-worker/`
  (SharedWorker is not in the engine) and the `.worker.js` test (listed in `needs-javascript.txt`). Left out because they
  need the WPT server's Python handlers (`resources/message.py`, `message2.py`, `last-event-id.py`, `last-event-id2.py`,
  `reconnect-fail.py`, `status-error.py`, `status-reconnect.py`, `cors.py`, `cors-cookie.py`): the `.any.js` and
  `.window.js` tests `event-data`, `eventsource-close`, `eventsource-constructor-document-domain`,
  `eventsource-constructor-stringify`, `eventsource-cross-origin-redirect-origin`, `eventsource-cross-origin`,
  `eventsource-eventtarget`, `eventsource-onmessage-trusted`, `eventsource-onmessage`, `eventsource-onopen`,
  `eventsource-prototype`, `eventsource-reconnect`, `eventsource-request-cancellation`, `eventsource-url`, every `format-*`
  test, `request-cache-control`, `request-credentials`, `request-redirect` and `request-status-error` (listed in
  `needs-javascript.txt`), the pages `eventsource-constructor-url-multi-window.htm` and `eventsource-onmessage-realm.htm`,
  and in `eventsource/dedicated-worker/` the pages `eventsource-close`, `eventsource-close2`, `eventsource-onmessage`,
  `eventsource-onopen`, `eventsource-prototype` and `eventsource-url` with their scripts. Their pages run in the nightly
  run of every page (`--wpt-testharness-all`), not in the default one.
- WebAssembly (#1253), at the same commit: all of `wasm/jsapi/` and `wasm/webapi/` (tests, their helper scripts such as
  `wasm/jsapi/wasm-module-builder.js` and `assertions.js`, and the `.wasm` resources) except the WPT server's Python
  handlers. Their `.any.js` tests with a window variant run through the generated wrapper pages of #1249 (below) in the
  nightly run of every page; the static server serves `.wasm` as `application/wasm`. The tentative and `.sub.` ones
  (JS Promise Integration, ESM integration, the type reflection and GC proposals, `origin.sub.any.js`) are left out as
  above and listed in `needs-javascript.txt`. The `.headers` files that give some resources a wrong or no MIME type are
  wptserve's, so those subtests fail here.
- New windows (#1270), at the same commit: `html/browsers/windows` and `html/browsers/the-window-object/open-close`
  (recursively: their testharness.js pages, `.window.js` tests and support pages), with the two helper scripts they name
  outside the directories, `/common/PrefixedLocalStorage.js` and `/common/PrefixedPostMessage.js`. Left out as above:
  tentative, `.sub.`, `-manual` and `-print` pages, the webdriver page (`script-closable-webdriver.html`) and the WPT server's
  Python handler (`resources/window-name-stash.py`). Many pages need cross-origin hosts, `document.domain` or same-origin
  access through a WindowProxy, which the static server and the engine do not offer, so those subtests fail here. Their pages
  run in the nightly run of every page (`--wpt-testharness-all`), not in the default one.
- Downloads and blob URLs (#1272), at the same commit: `FileAPI/url/` (its testharness.js pages, `.any.js` and
  `.window.js` tests, the reftest `url_xmlhttprequest_img.html` with its reference, and `resources/`) and
  `html/semantics/links/downloading-resources/` (the `download-referrerpolicy` pages and their script), with
  `/images/blue96x96.png` and `/resources/chromium/enable-hyperlink-auditing.js`, which they load. Left out as above: the
  `.sub.html` pages (`cross-global-revoke`, `multi-global-origin-serialization`, `unicode-origin`) and the `-manual`
  pages; left out because they need the WPT server's Python handler `resources/inspect-header.py`: every `header-origin*`
  and `header-referrer*` page with `header-origin.js` and `header-referrer.js`. Their pages run in the nightly run of
  every page (`--wpt-testharness-all`), and on a ticket branch that changes them.
- File API (#1273), at the same commit: all of `FileAPI/` except `FileAPI/url/` (blob URLs come with the downloads
  ticket), with its support files and the WPT server's Python handler of `file/resources/` copied unchanged (not run here).
  Its `.any.js` and `.window.js` tests run through the generated wrapper pages of #1249 in the nightly run of every page;
  the idlharness tests miss `resources/webidl2/` and the IDL files, and the `-manual`, `.sub.` and `.worker.js` tests are
  left out as above.
- Selection and Range (#1383), at the same commit: all of `dom/ranges` and `selection` (their testharness.js tests,
  reftests and support files), with `editing/include/tests.js`, which `selection/` names (the other files they name were
  vendored already). Their testharness.js pages run in the nightly run of every page (`--wpt-testharness-all`): 221 of
  530 subtests passed when they were vendored (dom/ranges 145 of 205, selection 76 of 325); most `dom/ranges` pages stop
  in `dom/common.js`, which needs `new Document()`. The new APIs (`splitText`, `normalize`, ranges, `getSelection`) move
  vendored pages of other directories too: the 55 testharness.js pages that use them (`dom/nodes`, `custom-elements`,
  `inert`, `shadow-dom` and others) went from 280 to 334 of 680 subtests, run before and after the change.
  `baseline-testharness-all.txt` went up by both (14053 + 54 + 221 of 51838 + 530). Their reftests are not in the
  reftest run.
- execCommand (#1421), at the same commit: the `editing/run/` pages of the commands of #1421 (bold, italic, underline, strikethrough, subscript, superscript, inserttext, inserthtml, delete, forwarddelete, insertparagraph, insertlinebreak, createlink, unlink, insertorderedlist, insertunorderedlist, indent, outdent, formatblock, removeformat, the four justify pages, forecolor, backcolor, fontname, fontsize, insertimage, inserthorizontalrule; upstream has no page for selectAll, styleWithCSS and defaultParagraphSeparator), their `editing/data/*.js` and `editing/include/implementation.js` and `reset.css`. The runner runs each page once per `<meta name=variant>` (1000 subtests each, as wptserve does). Each variant runs its cases in one synchronous script, which the engine stops at its 5 s script time limit; the runner then counts the subtests that finished as a harness error (before #1421 the page just waited for a result that never came, so all of them timed out), so the counts depend on the machine's speed. Measured in the ticket run of #1421 (2 cores, 10 s per page): 95 variants, 20520 of the 26113 reported subtests passed (78.6 %); 30 variants stopped at the script limit with their subtests, 9 finished, 56 reported nothing within 10 s. Per command (passed of reported): bold 552/815, delete 763/1000, fontname 643/810, fontsize 742/888, forecolor 811/986, formatblock 1737/1876, forwarddelete 1523/2000, indent 587/834, inserthtml 1011/1355, inserthorizontalrule 721/981, insertimage 539/704, insertparagraph 2593/3173, inserttext 543/794, insertunorderedlist 622/842, italic 52/73, justifycenter 2015/2325, justifyfull 1257/1619, justifyright 1151/1360, removeformat 910/1206, strikethrough 680/976, underline 783/1101, unlink 285/395; backcolor, createlink, insertlinebreak, insertorderedlist, justifyleft, outdent, subscript, superscript reported nothing within 10 s (no rate). `baseline-testharness-all.txt` went up by them (14328 + 20520 of 52368 + 26113 + 56, a timed-out variant counting as one); with the dom/events pages of the default run, whose `baseline-testharness.txt` went from 209 of 741 to 218 of 765 (compareDocumentPosition, and the dom/events pages with variants now running once per variant).
- Web Animations (#1429), at the same commit: all of `web-animations/` (its testharness.js tests, reftests and support
  files; `testcommon.js` and `resources/timing-utils.js` were here already, unchanged) except `animation-trigger/` and the
  other tentative files, the crash tests (`crashtests/` and `-crash`), `META.yml`, the WPT server's Python handler
  `resources/xhr-doc.py` (so `interfaces/Animatable/animate-no-browsing-context.html` does not find it) and
  `interfaces/TimelineTrigger/constructor.html` (scroll and view timelines, out of scope). `idlharness.window.js` misses
  `resources/WebIDLParser.js`, as the other idlharness tests do. Its testharness.js pages run in the nightly run of every
  page: 754 of 1318 subtests passed when they were vendored (135 pages, 16 timed out). The 33 testharness.js pages of
  other directories that use the API (`css/css-grid/animation`, container queries, `css/css-shadow` and others) went from
  0 of 47 to 3 of 49 subtests, run before and after the change. `baseline-testharness-all.txt` went up by both
  (14328 + 754 + 3 of 52368 + 1318 + 2). Its reftests are not in the reftest run.
- Streams and compression (#1430), at the same commit: all of `streams/` and `compression/` (their testharness.js pages,
  `.any.js` and `.window.js` tests, `resources/` folders and `compression/third_party/pako/`, MIT, with its license).
  Left out as above: tentative tests (`owning-type*`, `invalid-realm`, `decompression-brotli-large-window`), `crashtests/`
  and `-crash` pages, `META.yml`, `WEB_FEATURES.yml` and READMEs; the tentative and crashtest script tests are listed in
  `needs-javascript.txt`. `encoding/streams` came with #1249. Measured when they were vendored: `streams/` 1189 of 1293
  subtests (92.0 %; piping 227 of 230, readable streams 337 of 356, byte streams 233 of 248, writable streams 191 of 191,
  transform streams 130 of 133, transferable 53 of 83), `compression/` 235 of 316, `encoding/streams` 104 of 119.
  `baseline-testharness-all.txt` went up by the two new directories (14328 + 1189 + 235 of 52368 + 1293 + 316); the
  change of `encoding/streams`, which had no `TextEncoderStream`/`TextDecoderStream` before, comes with the next nightly
  run. `streams/transferable/window.html` passes 1 of 4: its case that posts a stream on a MessagePort and closes that
  port at once times out (closing a port here drops what it has not delivered yet, unlike HTML), and the two cases after it
  do not run; without that case they pass. Their pages run in the nightly run of every page (`--wpt-testharness-all`), not
  in the default one.
- `resources/testharnessreport.js` is NOT upstream's: it is our own hook, which writes the harness status and every
  subtest result to the console as one line (`wpt-testharness-result {json}`), and each finished subtest at once
  (`wpt-testharness-subtest {json}`), for the runner. Keep it when updating.
- Permissions Policy (#1425), at the same commit: the testharness.js pages of `permissions-policy/` that need nothing the
  runner's static server lacks (no `.sub.` pages, no `.https.` pages, no tentative files, no `experimental-features/` and
  `reporting/`): `historical.html`, `historical-feature-policy-header.html`, `picture-in-picture-supported-by-permissions-policy.html`,
  `policy-extends-to-data-url-all.html`, `policy-extends-to-sandbox.html` and `policy-extends-to-sandbox-all.html`, their
  `.headers` files, and the resources they load (`resources/historical-iframe.html`, `resources/sandbox-self.html` with its
  `.headers`, `resources/nested-sandbox.html`). The static server sends no `.headers` files, so the pages that test a
  response header see none. `idlharness.window.js` is left out (`/resources/WebIDLParser.js` is not vendored). Their pages
  run in the nightly run of every page (`--wpt-testharness-all`), not in the default one.
- Fullscreen API (#1507), at the same commit: all of `fullscreen/` (`api/`, `model/`, `rendering/` with their
  `resources/`, and `trusted-click.js`, here already); the files they name outside it (`/resources/testdriver.js`,
  `testdriver-vendor.js`, `testdriver-actions.js`, `/common/top-layer.js`, `/images/red.png`) were here already. Left out
  as above and listed in `needs-javascript.txt` (19 tests): `.sub.` (9, with the two `.sub.` resources they load),
  tentative (3) and `crashtests/` (6), and `idlharness.window.js` (`/resources/WebIDLParser.js` is not vendored); also
  `META.yml` and `WEB_FEATURES.yml`. Almost every test enters fullscreen with a click or `bless()` of testdriver.js, which
  the runner does not drive: `needs-https-or-devices.txt` names the 73 vendored tests that need it (72 `testdriver`, one
  of them also `https`), among them the 6 reftests of `rendering/`, which run nowhere (`fullscreen` is no reftest
  directory of the runner, and a reftest that cannot enter fullscreen only shows the page before it). Measured when they
  were vendored (2 cores): testharness.js subtests 92 of 183 (50.3 %, 77 pages, 53 timed out): `fullscreen/api` 91 of
  161, `fullscreen/model` 0 of 12, `fullscreen/rendering` 1 of 10. The 11 pages without testdriver passed 91 of 95
  subtests (`historical.html` 85 of 85); the 66 testdriver pages 1 of 88. `baseline-testharness-all.txt` went up by them
  (41196 + 92 of 92732 + 183). Their pages run in the nightly run of every page (`--wpt-testharness-all`), not in the
  default one.
- CSSOM, forms, WebRTC and media capture (#1482), at the same commit: all of `css/cssom/`, `html/semantics/forms/`,
  `webrtc/` and `mediacapture-streams/` (their reftests with their references, testharness.js pages, `.window.js` tests
  and support files, `webrtc/third_party/sdp/`, MIT, with its license), with the files they name in `src`, `href`,
  `data`, `url()`, `@import` and script imports, recursively, also outside the directories (new here:
  `css/css-fonts/support/font-family-keywords.js`, `css/support/a-green.css`, `b-green.css`, `c-red.css`,
  `color-testcommon.js`, `media/poster.png`, `media/test-v-128k-320x240-24fps-8kfr.webm` and
  `pointerevents/pointerevent_support.js`; the others were here already). Left out as above and listed in
  `needs-javascript.txt` (188 tests): tentative (63), `-crash` and `crashtests/` (70), `-manual` (50) and `.sub.` (5);
  the directories have no `-print` and no worker-only tests. Also left out: the WPT server's Python handlers (5 in
  `html/semantics/forms/`, so the form submission pages that post to them fail), `META.yml`, `WEB_FEATURES.yml`, READMEs
  and `webrtc/tools/` (a Node codemod, no test). The runner has no https and no fake media devices, and does not drive
  testdriver.js: `needs-https-or-devices.txt` names the 325 vendored tests (341 with Picture-in-Picture, #1508) that need one of these (`https`: an `.https.`
  page, which the static server serves over http, so it is no secure context; `testdriver`: user input or permissions
  through testdriver.js; `devices`: calls `getUserMedia`, `enumerateDevices` or `getDisplayMedia`), and they are
  expected to fail: `css/cssom` none, `html/semantics/forms` 165 (164 testdriver, 1 https), `webrtc` 103 (102 https, 17
  testdriver, 11 devices), `mediacapture-streams` 57 (57 https, 47 testdriver, 54 devices). Measured when they were
  vendored (2 cores): reftests `css/cssom` 5 of 9, `html/semantics/forms` 49 of 149 (they run in the reftest run, as
  `css` and `html/semantics` are among its directories); testharness.js subtests
  (1098 pages, 107 timed out) `css/cssom` 2267 of 3841 (59.0 %), `html/semantics/forms` 1629 of 5371
  (30.3 %), `webrtc` 9 of 1830 (0.5 %; most pages stop without `RTCPeerConnection`), `mediacapture-streams` 6 of 215
  (2.8 %), together 3911 of 11257. Of these, the pages named in `needs-https-or-devices.txt` passed 13 of 1265 subtests
  (forms 4 of 439, webrtc 3 of 614, mediacapture-streams 6 of 212). `baseline.txt` went up by the reftests (4578 + 54 of 11209 + 158),
  `baseline-testharness-all.txt` by the testharness.js subtests (37285 + 3911 of 81475 + 11257). Their testharness.js pages run in
  the nightly run of every page (`--wpt-testharness-all`), not in the default one. Measured again 2027-01-01 (#1608, 2
  cores, 771 pages, 110 timed out), when their passed subtests went into `baseline-testharness-all-passed.txt`:
  `css/cssom` 1845 of 3090 (59.7 %), `html/semantics/forms` 1832 of 5367 (34.1 %).
- getUserMedia (#1506) changed no file here: `mediacapture-streams` now has `navigator.mediaDevices`, `MediaStream`,
  `MediaStreamTrack` and `OverconstrainedError`, and the runner answers permission requests "only this time" and starts
  its engine with GStreamer's test device. Measured on 2 cores in a container without GStreamer (so with no device:
  getUserMedia rejects NotFoundError there): its testharness.js subtests went from 6 of 213 (2.8 %) on main to 49 of
  211 (23.2 %; 59 pages, 11 timed out). `baseline-testharness-all.txt` went down and up by them (41288 + 43 of
  92915 − 2). With GStreamer's base plugins the test device runs and more pass.
- Picture-in-Picture (#1508), at the same commit: the testharness.js pages of `picture-in-picture/` and all of
  `picture-in-picture/resources/`, with the media they load (`media/movie_5.mp4`, `movie_5.webm`, `sound_5.mp3` and
  `sound_5.oga`; `/common/media.js` and `shadow-dom/resources/shadow-dom.js` were here already). Left out and listed in
  `needs-javascript.txt`: `idlharness.window.js` (`/resources/WebIDLParser.js` is not vendored) and
  `permissions-policy.https.sub.html` (`.sub.`); also `META.yml` and `WEB_FEATURES.yml`. Every one of the 16 pages enters
  Picture-in-Picture through `test_driver.bless` (a user gesture), which the runner does not drive, so all 16 are in
  `needs-https-or-devices.txt` (`testdriver`, 341 tests there now) and expected to fail beyond their subtests without a
  gesture. Their pages run in the nightly run of every page (`--wpt-testharness-all`), not in the default one; the
  baselines are unchanged.
- WebCodecs (#1512), at the same commit: all of `webcodecs/` (163 files, 0.9 MB): its 11 testharness.js pages, its 75
  `.any.js` and 6 `.window.js` tests (every `.any.js` has a window global; 180 window pages with their
  `// META: variant=`s), the `.headers` files of the `crossOriginIsolated` tests, the helper pages and scripts (`utils.js`,
  the `*-utils.js` and `*-setup.js` scripts, `webgl-test-utils.js`, the four `.helper.html` pages,
  `serialization.crossAgentCluster.serviceworker.js`) and every media file (0.35 MB together): the video samples
  (`av1.mp4`, `h264.mp4`, `h264_444.mp4`, `h264_interlaced.mp4`, `h264_sei.mp4`, `h265.mp4`, `vp8.webm`, `vp9.mp4`,
  `four-colors.mp4` and the Annex B streams `h264.annexb`, `h264_sei.annexb`, `h265.annexb`), the audio samples (`sfx-*`
  and `sfx.*`: AAC in MP4 and ADTS, FLAC, MP3, Opus and Vorbis in Ogg, PCM, A-law and µ-law in WAV) and the images
  (`four-colors*` in AVIF, GIF, JPEG, PNG and WebP, `animated-zero-delay.gif`, and `pattern.png`, which no test names).
  The files they name outside it were here already (`/common/media.js`, `/common/get-host-info.sub.js`,
  `/resources/idlharness.js`, `/service-workers/service-worker/resources/test-helpers.sub.js`,
  `/webrtc/RTCPeerConnection-helper.js`); `/resources/WebIDLParser.js`, which `idlharness.https.any.js` names, is not
  upstream. Left out as above: the `.sub.` page `videoFrame-construction.crossOriginSource.sub.html`, the four `-crash`
  pages (`image-decoder-disconnect-readable-stream-crash`, `image-decoder-transfer-nondetachable-crash`,
  `imagedecoder-bmp-in-ico-crash` and `imagedecoder-zero-length-crash`, all `.https.html`), `META.yml`, `WEB_FEATURES.yml`
  and the README; the directory has no tentative, `-manual` and `.worker.js` tests. 54 of the vendored tests are
  `.https.` pages or scripts (no secure context here); the static server sends no `.headers` files (so the
  `crossOriginIsolated` tests are not cross-origin isolated), has no second origin for the `crossAgentCluster` and
  `crossOrigin` pages, and serves the audio and video files and `.avif` as `application/octet-stream`. Their pages run in
  the nightly run of every page (`--wpt-testharness-all`), not in the default one. Measured in the ticket run of #1512
  (only `webcodecs/`, 2 cores, the runner's 60 s budget, no GStreamer in the container, so `isConfigSupported` says no
  to every codec and the tests that decode or encode fail early): 183 of 963 subtests passed (19.0 %) on 162 pages, 6 of
  them timed out, 28 with a harness error; the budget left 29 more pages unrun. `baseline-testharness-all.txt` went up by
  them (41288 + 183 of 92915 + 963 + 29, a page the budget left unrun counting as one, as a timed-out variant of #1421).
- The runner's reftest run takes the reftests of `css/` (so also `css/css-shadow/`), of the JavaScript directories, of
  `html/canvas/`, of the dialog, popover and inert directories, of `shadow-dom/`, `intersection-observer/`,
  `resize-observer/` and `svg/`; its testharness run takes every testharness.js page that is no reftest and the generated window
  pages of the `.any.js` and `.window.js` tests.
- Web Audio (#1510), at the same commit: `webaudio/the-audio-api/` (recursively) with `webaudio/resources/`, `webaudio/js/`
  (without `worklet-recorder.js`, which only the worklet pages use),
  `webaudio/historical.html`, its `README.md` and `META.yml`. Left out, as the ticket says: the folders of AudioWorklet
  (`the-audioworklet-interface`) and of the MediaElement and MediaStream nodes (`the-mediaelementaudiosourcenode-interface`,
  `the-mediastream*`), every other file that uses AudioWorklet, MediaStream or a media element source
  (`the-audio-api/the-convolvernode-interface/active-processing.https.html`,
  `the-audio-api/the-audiobuffersourcenode-interface/active-processing.https.html`,
  `the-audio-api/the-audiocontext-interface/processing-after-resume.https.html`,
  `the-audio-api/the-audiocontext-interface/audiocontext-suspend-resume-close.html`,
  `the-audio-api/the-audionode-interface/audionode-connect-method-chaining.html`,
  `the-audio-api/the-audioparam-interface/k-rate-audioworklet-connections.https.html`,
  `the-audio-api/the-audioparam-interface/k-rate-audioworklet.https.html`,
  `the-audio-api/the-audioparam-interface/audioparam-nominal-range.html`,
  `the-audio-api/the-channelmergernode-interface/active-processing.https.html`),
  `the-audiocontext-interface/suspend-with-navigation.html` (it needs the back-forward cache's helpers) and
  `webaudio/idlharness.https.window.js` (it needs the IDL files). Its testharness.js pages run in the nightly run of every
  page (`--wpt-testharness-all`) and in a ticket run that changes them, not in the default one.
  Passing since #1573: an oscillator at or above Nyquist is silent (`detune-limiting`), a buffer source started without a
  buffer ends at once (`audiobuffersource-start-null-buffer`), the `latencyHint` checks, the destination's
  `channelCount` (1 to `maxChannelCount` for an AudioContext) and `numberOfOutputs` (0), a buffer source outputs one
  channel when it does not play (`audiobuffersource-output-channel-count`), the equal-power gains of the stereo panner
  and the panner in double precision (`the-stereopanner-interface/no-dezippering`, `stereopannernode-panning`,
  `panner-equalpower`, `automation-changes`), the float checks of
  `setPosition`, `setOrientation` and `createPeriodicWave`, SharedArrayBuffer views refused by `copyFromChannel`
  and `copyToChannel`, negative playback rates with their loop and offset rules (`audiobuffersource-playbackrate-negative`),
  the delay's output channel count following the delayed input (`delaynode-channel-count-1`), the sub-sample start
  of a buffer source at a quantum boundary and its grain duration counted from the start time (`sub-sample-scheduling`;
  `sub-sample-buffer-stitching` no longer fails at its first boundary but now checks its 88200 samples one by one into
  the script time limit), the panner's position, orientation and listener followed sample by sample when they change
  within a quantum, with the azimuth, distance and cone in double precision (`panner-equalpower-stereo`,
  `panner-automation-equalpower-stereo`, `panner-automation-position`, `test-pannernode-automation`, `k-rate-panner`),
  a parameter's `value` as its intrinsic value without what its inputs add (`biquad-automation`), linear ramps in
  float as Chrome computes them (`k-rate-audiobuffersource-connections`, and `audioparam-close`'s ramp shorter than
  FLT_MIN), a value curve that starts at the time of another event (`audioparam-setValueCurve-exceptions`,
  `event-insertion`), `cancelScheduledValues` inside a running value curve removing the curve
  (`cancel-scheduled-values`), `cancelAndHoldAtTime` at the start of a value curve removing it and holding the value
  before it (`audioparam-cancel-and-hold`), and HRTF on the public-domain IRCAM composite responses Chrome ships
  (`offline-hrtf-active-immediately`, `panner-hrtf-negative-elevation`; the data set was chosen in #1573).
  What still fails (3800 of 3973 subtests pass, measured 2026-12-29 in #1573 on the webaudio pages alone; a page at the
  script time limit counts one subtest, so the total moves with the machine's load; #1510 measured 3696 of 3970):
  - Rendering compared with expected buffers: the convolver's precision (`convolution-mono-mono`: the convolver works in
    double precision and renders the page's triangle exactly, every sample its integer; the page divides its largest
    deviation by the expected value there, which is then the 3.6e-14 left where the expected value is 0, so x/0, and an
    exact result would be 0/0; the page passes only with float rounding inside the triangle, as Chrome's convolver has;
    decided in #1573 on 2026-12-29: the convolver stays exact and the page stays open).
  - Interfaces the engine does not have, deferred in #1573 with their reasons: `renderSizeHint` and `renderQuantumSize`
    (the renderer's quantum is the fixed 128 frames of the graph contract; another size changes the contract and every
    node's processing), `OfflineAudioContext.close` and incremental rendering (`startRendering(frames)` and `length:
    null` build on `renderSizeHint`), `playbackStats` (it needs the underrun and latency figures of a real audio output,
    which the runner has none of), `ScriptProcessorNode` (deprecated; it needs script callbacks between quanta of the
    render thread), `setSinkId` (not in #1510).
  - The runner and documents: contexts of removed or navigated frames and other realms
    (`audiocontext-not-fully-active`, `*-detached-execution-context`, `*-after-discard`, `audionode-iframe`,
    `getoutputtimestamp-cross-realm`), real-time pages that wait for a running context the runner never activates
    (`test-analyser-minimum`, `test-analyser-resume-after-suspended`, `constructor-allowed-to-start`,
    `audiocontext-state-change-after-close`, `audiocontext-suspend-resume`), and pages that hit the script time limit,
    depending on the machine's load (`k-rate-dynamics-compressor-connections`, `audiochannelmerger-disconnect`,
    `retrospective-setValueAtTime`, `set-target-conv`, `maxdelay-rounding`, `k-rate-panner` and `automation-changes`,
    which pass with a longer limit, `audiobuffersource-duration-loop-playbackrate` with its 36000 single assertions,
    `sub-sample-buffer-stitching` with 88200; these two render within their pages' thresholds, checked in C# in #1573,
    but even with a 60 s script limit they run into testharness.js's own timeout: the speed of the script engine; decided
    in #1573 on 2026-12-29: both stay open as pages at the script time limit).
- AudioWorklet and the MediaStream and MediaElement nodes (#1511), at the same commit: what #1510 left out for them, that is
  `webaudio/the-audio-api/the-audioworklet-interface/` (with `processors/`), `the-mediaelementaudiosourcenode-interface/`,
  `the-mediastreamaudiodestinationnode-interface/`, `the-mediastreamaudiosourcenode-interface/`, `webaudio/js/worklet-recorder.js`,
  the nine pages of `the-audio-api/` that #1510 left out because they use them (the `active-processing` pages, `processing-after-resume`,
  `audiocontext-suspend-resume-close`, `audionode-connect-method-chaining`, `k-rate-audioworklet*`, `audioparam-nominal-range`),
  and `media/sine440.mp3`, which the media element pages play. They run as the other webaudio pages (nightly, and in a ticket
  run that changes them). Measured 2026-12-28 on these 61 pages alone: 183 of 344 subtests pass, 22 pages time out, 1 hits the
  script time limit. Per folder: `the-audioworklet-interface` 87 of 134 (42 pages), `the-mediaelementaudiosourcenode-interface`
  10 of 20 (5 pages), `the-mediastreamaudiodestinationnode-interface` 4 of 5 (2 pages), `the-mediastreamaudiosourcenode-interface`
  2 of 77 (3 pages), the nine other pages 80 of 108. What still fails, from the runner's notes (not examined page by page):
  - Interfaces the engine does not have (see above): `renderSizeHint` (`audioworklet-rendersizehint`), SharedArrayBuffer
    (`audioworklet-postmessage-sharedarraybuffer`) and `setSinkId` (`setSinkId-with-MediaElementAudioSourceNode`).
  - Pages without a result within 10 s: `audioworkletnode-onerror`, `audioworkletprocessor-promises`,
    `audioworkletprocessor-unconnected-outputs`, `audioworkletnode-output-channel-count`, `process-parameters`,
    `audioworkletprocessor-process-frozen-array`, `audioworkletprocessor-process-zero-outputs`, `audioworklet-denormals`,
    `audioworklet-audioparam-iterable`, the three `active-processing` pages, `audiocontext-suspend-resume-close`,
    `audionode-connect-method-chaining`, the playback steps of `cors-check` and `no-cors`, `mediastreamaudiosourcenode-ctor`,
    `mediastreamaudiosourcenode-routing` and `mediastreamaudiosourcenode-from-context-with-different-rate` (74 subtests; it
    needs getUserMedia). `simple-input-output` hits the script time limit.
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
