# Bot checks and big-site sign-ins in ManagedWebEngine (#1389)

Which bot checks and sign-in pages of everyday use pass in ManagedWebEngine, and if not, why. No fix in this ticket; the
follow-ups are proposed at the end.

## How it was measured

- List: [tests/bot-checks.txt](../../tests/bot-checks.txt), run with the real-site tool, locally only (not in the nightly
  workflow or CI):
  `dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- tests/bot-checks.txt artifacts/bot-checks --firefox-mask --settle-seconds 8`
- Run of 2026-12-16 in the agent container (Linux, headless engine in process per site, system fonts), on main after #1380
  (iframes inserted by script), Playwright's Chromium 156.0.8078.4 headless. Each site three times: the engine with its own
  identity, the engine with the Firefox mask for the site (`SetUserAgentMasks` with the site's registrable domain, #1274),
  and Chromium. Load event (timeout 30 s), then 8 s to settle, then the evidence and the screenshots. No cookies kept, nothing
  clicked or typed, no account used.
- Evidence per page: final URL, title, the first 300 characters of the text, iframes in the document, documents committed,
  console and uncaught script errors, failed requests, script and task time and the long tasks (the engine's
  `GetPerformanceMetrics`). The run's artifacts are `artifacts/bot-checks/` (`summary.md`, `results.json`, per site
  `engine.png`, `engine-firefox.png`, `chromium.png` and the full pages); the first screens and `results.json` of this run are
  kept next to this report in [bot-checks/](bot-checks/), so the links below work without the artifacts.
- Temporary diagnostics (local pages in the engine, not committed): an explicit `turnstile.render` with Cloudflare's test
  site key, an iframe appended to a closed shadow root, and a `<noscript>` element read back by script.
- Chromium's script and task time of this run are not usable: the tool switched Chromium's Performance domain on only after
  the load, so it counted nothing (fixed in the tool afterwards; Chromium's long tasks are from a `longtask` observer and are
  valid). Its numbers are left out below.
- Limit: the sign-in pages are checked up to the identifier step (the first form). The password step needs an account name,
  and the ticket rules out real accounts and typing; for Google and Microsoft the engine never reaches the identifier form, so
  the password step is moot for now.

## Overview

States: **passed** (the check or form works as in a browser), **challenge shown** (an interactive check waits for a person,
as in a real browser), **blocked** (the site refuses the browser), **error page** (the site shows its "not supported" or
"JavaScript off" page), **broken** (the widget or page does not come up, without a message from the site).

| Site | Engine (own) | Engine (Firefox mask) | Chromium (headless) | Cause class |
|---|---|---|---|---|
| [Cloudflare Turnstile demo](https://demo.turnstile.workers.dev/) | broken: no widget | broken: no widget | passed ("Success!") | iframe problem (iframe in a shadow root) |
| [Cloudflare managed challenge](https://www.scrapingcourse.com/cloudflare-challenge) | broken: noscript text, challenge never runs | same | challenge shown (checkbox) | missing feature (`<noscript>`), iframe problem; rest unknown |
| [reCAPTCHA v2 demo](https://www.google.com/recaptcha/api2/demo) | error page in the noscript fallback ("Please upgrade to a supported browser") | error page in the fallback ("Please enable JavaScript") | passed (checkbox shown) | missing feature (`<noscript>`), user agent; widget not rendered: unknown |
| [hCaptcha demo](https://accounts.hcaptcha.com/demo) | broken: "Your browser plugins or privacy policies are blocking the hCaptcha service" | same | passed (checkbox shown) | unknown (script time high) |
| [Google sign-in](https://accounts.google.com/ServiceLogin) | error page: "Couldn't sign you in … doesn't support JavaScript" | same, after the script ran out of memory | passed (identifier form) | missing feature (`<noscript>`); script memory limit; user agent decides the flow |
| [Microsoft sign-in](https://login.microsoftonline.com/) | error page: `/jsdisabled`, "JavaScript is required to sign in" | same | passed (identifier form) | missing feature (`<noscript>`) |
| [GitHub sign-in](https://github.com/login) | broken: form styled but script errors (after #1402: other errors, see below) | same | passed (form) | ~~missing web API (`reportError`), script error (`super class is not a constructor`)~~ fixed in #1402; now missing CSSOM (`insertRule`), unknown script errors; script time |

TLS fingerprint: no site in this list blocked the engine before its first document; every page answered the engine with
the same HTTP status as Chromium (the managed challenge answers 403 to both). So no failure here is attributed to TLS; the
managed challenge never gets far enough to tell (see below).

## Per site

Paths are below [bot-checks/](bot-checks/). Script and tasks: the engine's cumulative script time and engine-thread task time
in ms; long tasks: count (sum).

### Cloudflare Turnstile demo

| | Engine (own) | Engine (Firefox mask) | Chromium |
|---|---|---|---|
| State | broken: form without the widget | same | passed: widget "Success!" (test site key) |
| Screenshot | [engine](bot-checks/cloudflare-turnstile/engine.png) | [engine-firefox](bot-checks/cloudflare-turnstile/engine-firefox.png) | [chromium](bot-checks/cloudflare-turnstile/chromium.png) |
| HTTP, load | 200, 3.5 s | 200, 3.4 s | 200, 0.4 s |
| Errors, failed requests | 0, 0 | 0, 0 | 0, 0 |
| Script, tasks | 218 ms, 2431 ms | 210 ms, 2673 ms | – |
| Long tasks | 3 (2238 ms); 2024 ms "Other" on the page, 151 ms in `api.js` | 4 (2495 ms) | 0 |

Cause: **iframe problem**. Turnstile's `api.js` loads and runs without an error; `turnstile.render` returns a widget id and
adds its hidden `cf-turnstile-response` input, then appends its iframe
(`https://challenges.cloudflare.com/cdn-cgi/challenge-platform/…/turnstile/…`) into a **closed shadow root**
(`attachShadow({mode: "closed"})`, seen by wrapping `attachShadow` in the diagnostic page). In the engine that iframe stays
0×0 with `contentWindow === null`; a plain iframe appended to a closed shadow root gets a box but no document and no `load`
event either. #1380 gives iframes in the document a browsing context, not iframes in a shadow tree. The Firefox mask changes
nothing. (`iframes: 0` in Chromium too: the shadow root is closed, so the document's query cannot see it.)

After #1401 (2026-12-17, headless engine in process, 18 s after load): the challenge iframe in the closed shadow root gets its
browsing context, loads `challenges.cloudflare.com` and runs its script, which now stops with the uncaught
`TypeError: Cannot convert a BigInt value to a number` in the frame's document (line 1 of the challenge page's script). The
widget still does not show: its box stays 0 px high, the `cf-turnstile-response` input stays empty. Next cause: the
BigInt-to-number conversion in the script engine, not frames. Out of process (site isolation) the challenge frame is
cross-site and its `postMessage` to the page is not relayed between renderers (contracts.md 9.81, 9.104).

### Cloudflare managed challenge (scrapingcourse.com)

| | Engine (own) | Engine (Firefox mask) | Chromium |
|---|---|---|---|
| State | broken: "Enable JavaScript and cookies to continue", title "Just a moment..." | same | challenge shown: "Verify you are human" checkbox (headless Chromium is challenged too) |
| Screenshot | [engine](bot-checks/cloudflare-challenge/engine.png) | [engine-firefox](bot-checks/cloudflare-challenge/engine-firefox.png) | [chromium](bot-checks/cloudflare-challenge/chromium.png) |
| HTTP, load | 403, 2.5 s | 403, 2.5 s | 403, 0.7 s |
| Errors | 2 × CSP "Refused to load the image 'data:image/svg+xml…'" | same | 403 resource, Cloudflare's own `%c` console probes |
| Failed requests | the 403 document | same | the 403 document, `brunhild.challenges.cloudflare.com` (name not resolved), a 401 of the challenge platform |
| Documents | 1 | 1 | 3 |
| Script, tasks | 34 ms, 1974 ms | 43 ms, 1949 ms | – |
| Long tasks | 2 (1937 ms); 1883 ms "Other" on the page | 2 (1894 ms) | 4 (590 ms) |

Causes: **missing feature** (`<noscript>`): the engine shows the page's `<noscript>` text, which a browser with scripts on
never shows (see Google below for the proof). **Iframe problem**: the challenge's widget is Turnstile, which needs the shadow
root iframe above. **Unknown**: only 34 ms of script ran and no request of the challenge platform left the engine (Chromium
made several), with no script error; why the orchestration script stops is not visible from the errors. The CSP refusals of
`data:` SVG images are no CSP bug: see follow-up 7 (the engine's check is right; its cause is the `<noscript>` parse). TLS fingerprint and
user agent cannot be judged while the challenge does not run.

### reCAPTCHA v2 demo

| | Engine (own) | Engine (Firefox mask) | Chromium |
|---|---|---|---|
| State | error page: the noscript fallback frame says "Please upgrade to a supported browser" | error page: the fallback says "Please enable JavaScript" | passed: "I'm not a robot" checkbox |
| Screenshot | [engine](bot-checks/recaptcha-v2/engine.png) | [engine-firefox](bot-checks/recaptcha-v2/engine-firefox.png) | [chromium](bot-checks/recaptcha-v2/chromium.png) |
| HTTP, load | 200, 3.2 s | 200, 3.2 s | 200, 0.6 s |
| Errors | CSP "Refused to apply inline style" (in the fallback frame) | same | 2 × `requestStorageAccess: Permission denied` |
| Iframes | 1 (the `<noscript>` fallback `api/fallback?k=…`) | 1 | 3 (anchor, bframe, …) |
| Script, tasks | 46 ms, 2322 ms | 33 ms, 2242 ms | – |
| Long tasks | 4 (2206 ms) | 4 (2115 ms) | 4 (450 ms) |

Causes: **missing feature** (`<noscript>`): the iframe the engine shows is the demo's `<noscript>` fallback, not the widget.
**User agent**: Google's fallback answers the own identity with "upgrade to a supported browser" and the Firefox identity
with "enable JavaScript", so Google decides by the user agent. **Unknown**: `api.js` inserted no widget iframe at all (Chromium:
3) and reported no error; only 46 ms of script ran.

### hCaptcha demo

| | Engine (own) | Engine (Firefox mask) | Chromium |
|---|---|---|---|
| State | broken: "Your browser plugins or privacy policies are blocking the hCaptcha service" | same | passed: "I am human" checkbox |
| Screenshot | [engine](bot-checks/hcaptcha/engine.png) | [engine-firefox](bot-checks/hcaptcha/engine-firefox.png) | [chromium](bot-checks/hcaptcha/chromium.png) |
| HTTP, load | 200, 3.9 s | 200, 4.2 s | 200, 0.3 s |
| Errors, failed requests | 0, favicon 404 | 0, favicon 404 | 0, 1 aborted logo |
| Iframes | 0 | 0 | 2 |
| Script, tasks | 2434 ms, 4371 ms | 2863 ms, 4940 ms | – |
| Long tasks | 5 (4311 ms); `api.js` 1308 ms and 1080 ms | 5 (4851 ms); `api.js` 1476 ms and 1306 ms | 5 (874 ms) |

Cause: **unknown**, with **script time** as a lead. hCaptcha's own message is its fallback when its frames do not come up;
no iframe is left in the document and no script error is reported. `api.js` alone takes about 2.4 s of script in the engine;
whether a time-out in `api.js` or a missing API gives up the widget is not visible without a deeper diagnostic.

### Google sign-in

| | Engine (own) | Engine (Firefox mask) | Chromium |
|---|---|---|---|
| State | error page: `/v3/signin/rejected?…&rhlk=js`, "Couldn't sign you in. The browser you're using doesn't support JavaScript, or has JavaScript turned off." | same page, after "Loading" | passed: identifier form ("Email or phone") |
| Screenshot | [engine](bot-checks/google-signin/engine.png) | [engine-firefox](bot-checks/google-signin/engine-firefox.png) | [chromium](bot-checks/google-signin/chromium.png) |
| HTTP, load | 200, 8.7 s | 200, 23.9 s | 200, 0.3 s |
| Flow | `WebLiteSignIn` | `GlifWebSignIn` (the full flow) | `WebLiteSignIn` (headless) |
| Errors | 0 (`bscframe` request cancelled) | "The script used more memory than allowed and was stopped." | 0 |
| Documents | 2 (identifier, then rejected) | 2 | 1 |
| Script, tasks | 2881 ms, 7844 ms | 7769 ms, 22765 ms | – |
| Long tasks | 9 (7765 ms); 3527 ms and 2508 ms on the identifier page | 17 (22724 ms); 7460 ms style and layout, 2128 ms in `boq-identity` script | 2 (285 ms) |

Causes: **missing feature** (`<noscript>`): the second document is Google's "JavaScript off" page (`rhlk=js`), which the
identifier page most likely reaches through a `<noscript>` refresh (not read from the page source in this run). The diagnostic proves the engine's parser builds `<noscript>`
content as elements and shows it while scripts run (`noscript.children.length === 1`, its text visible; a browser with
scripts on keeps it as text, unrendered), so a `<meta http-equiv=refresh>` inside it fires. **Script limits**: with the
Firefox mask Google serves its full flow, and the engine stops its script on the memory limit, with 7.5 s of style and
layout in one task. **User agent**: the flow differs by identity (lite for the own identity, full for Firefox). Whether
Google lets the engine log in after the identifier step stays open until the page gets that far.

### Microsoft sign-in

| | Engine (own) | Engine (Firefox mask) | Chromium |
|---|---|---|---|
| State | error page: `/jsdisabled`, "We can't sign you in. JavaScript is required to sign in." | same | passed: "Sign in" form |
| Screenshot | [engine](bot-checks/microsoft-signin/engine.png) | [engine-firefox](bot-checks/microsoft-signin/engine-firefox.png) | [chromium](bot-checks/microsoft-signin/chromium.png) |
| HTTP, load | 200, 5.0 s | 200, 5.2 s | 200, 0.6 s |
| Errors, failed requests | 0, 0 | 0, 0 | 0, 0 |
| Documents | 2 (authorize, then `/jsdisabled`) | 2 | 5 (redirects through office.com) |
| Script, tasks | 897 ms, 4135 ms | 892 ms, 4196 ms | – |
| Long tasks | 7 (4057 ms); 2345 ms on the authorize page, 788 ms in `ConvergedLogin_PCore` | 7 (4117 ms) | 6 (349 ms) |

Cause: **missing feature** (`<noscript>`), most likely: `/jsdisabled` is where Microsoft sends browsers without JavaScript, typically by a `<noscript>` refresh (not read from the page source in this run); the engine
follows it although its scripts run (Microsoft's script ran 0.9 s before). Identity makes no difference.

### GitHub sign-in

| | Engine (own) | Engine (Firefox mask) | Chromium |
|---|---|---|---|
| State | broken: page and form drawn, its scripts fail | same | passed: form |
| Screenshot | [engine](bot-checks/github-signin/engine.png) | [engine-firefox](bot-checks/github-signin/engine-firefox.png) | [chromium](bot-checks/github-signin/chromium.png) |
| HTTP, load | 200, 11.7 s | 200, 11.0 s | 200, 0.6 s |
| Script errors | `Uncaught ReferenceError: reportError is not defined`; 2 × `Uncaught TypeError: super class is not a constructor` | same | 0 |
| Script, tasks | 4658 ms, 9319 ms | 4181 ms, 8618 ms | – |
| Long tasks | 8 (8875 ms); 4303 ms in `settings-….js`, 3533 ms on the page | 7 (8103 ms); 3556 ms in `core-….js` | 2 (256 ms) |

Causes: **missing web API**: `reportError` (the global of the HTML standard). **Script error**: `super class is not a
constructor`: a class of GitHub's bundle extends a constructor the engine does not provide; which one is unknown (the
error names no class). **Script time**: 11 s to the load event, 4.7 s of script. Not a bot check: GitHub does not refuse
the engine.

**After #1402** (re-run of 2026-12-17, GitHub only, same command with `--settle-seconds 8`, Chromium 156.0.8078.4): `reportError`
is there, and the class was found with a temporary diagnostic (each `class … extends X` of the page's scripts wrapped in a
check of `X`, not committed): GitHub's bundle extends `(globalThis.DocumentFragment || EventTarget)`, and the engine's
`DocumentFragment` was no constructor. It is one now (`new DocumentFragment()`, DOM 4.7). Neither error is left; the
scripts now get further and stop on other errors, the same with the Firefox mask (7 each, Chromium 0):

| | Engine (own) | Engine (Firefox mask) | Chromium |
|---|---|---|---|
| HTTP, load | 200, 10.6 s | 200, 11.0 s | 200, 0.5 s |
| Script errors | 3 × `Uncaught TypeError: Cannot read property 'indexOf' of undefined`; `Uncaught TypeError: Property 'insertRule' of object is not a function`; `Uncaught TypeError: Property 'i' of object is not a function`; `Uncaught TypeError: Property 'n' of object is not a function`; `Uncaught Error: Unable to get document domain` | same | 0 |
| Script, long tasks | 5420 ms; 10 (8730 ms), 3355 ms in `settings-….js` | 5684 ms; 10 (9328 ms), 3845 ms in `core-….js` | 278 ms; 2 (213 ms) |

Next causes: **missing feature** (CSSOM: `CSSStyleSheet.insertRule` is not a function on the sheet GitHub writes to);
**unknown**: the `indexOf` of `undefined` errors and "Unable to get document domain" are GitHub's own errors, several now
reported through `reportError`; the `'i'`/`'n'` errors are most likely follow-ups of modules that failed before them.

## Classified causes

| Cause class | Sites | Evidence |
|---|---|---|
| Missing feature: `<noscript>` parsed and shown with scripts on | Microsoft, Google, reCAPTCHA (fallback shown), Cloudflare challenge (text shown) | diagnostic `noscript.children.length === 1`; `/jsdisabled` and `rejected?…rhlk=js` as second documents; noscript texts in the screenshots |
| Iframe problem: no browsing context for an iframe in a shadow root | Turnstile, Cloudflare challenge | diagnostic: Turnstile's iframe in a closed shadow root, 0×0, `contentWindow === null`; a plain iframe there gets no document |
| Missing web API | GitHub | ~~`reportError is not defined`~~ (fixed in #1402); `insertRule` not a function (after #1402) |
| Script error | GitHub | ~~`super class is not a constructor`~~ (`DocumentFragment`, fixed in #1402); `indexOf` of undefined, "Unable to get document domain" (after #1402, unknown) |
| Script time and limits | Google (Firefox mask), hCaptcha, GitHub | memory limit hit; long tasks of 1–7.5 s where Chromium's are under 0.4 s |
| User agent | reCAPTCHA, Google | different fallback text and sign-in flow per identity |
| TLS fingerprint | none observed | every site answered the engine as it answered Chromium |
| Unknown | reCAPTCHA (widget not rendered), hCaptcha (no frames), Cloudflare challenge (script stops) | no error, no failed request explains it |

## Proposed follow-up tickets (prioritised)

1. **`<noscript>` with scripting on** (P1, HTML parser and Core): parse `<noscript>` as raw text when scripting is enabled
   (HTML standard, "scripting flag"), so its content is neither rendered nor its `<meta refresh>` followed. Where: the
   AngleSharp parser's options in `ManagedWebEngine.Html.AngleSharp`. Expected effect: Microsoft and Google stop jumping to
   their "JavaScript off" pages, reCAPTCHA and the Cloudflare challenge stop showing their fallbacks; then the next blocker of
   each becomes visible. Smallest change with the largest effect in this list.
2. **Iframes in shadow trees** (P1, Core, frames of #1380): an iframe connected inside a shadow root (open or closed) gets
   its browsing context, navigates and fires `load` like one in the document. Expected effect: Turnstile's widget and the
   Cloudflare managed challenge's widget come up.
3. **`reportError` and the missing base class of GitHub's bundle** (P2, Script.Jint bindings): add `self.reportError`;
   find the constructor GitHub extends (a temporary diagnostic on `settings-….js`/`core-….js`) and provide it. Expected effect:
   GitHub's sign-in page scripts run without errors.
4. **Re-run this investigation after 1 and 2** (P2, tests): `tests/bot-checks.txt` with `--firefox-mask`; then classify the
   causes now marked unknown (reCAPTCHA widget, hCaptcha frames, Cloudflare challenge script) and check Google and Microsoft
   up to the password step. Expected effect: the next layer of causes, including whether TLS or the user agent decides.
5. **hCaptcha and reCAPTCHA widget diagnostics** (P2, Core/Script): a diagnostic page per widget (as done for Turnstile) to
   find why `api.js` inserts no frame without an error. Expected effect: a concrete missing API or limit per widget.
6. **Script memory and long tasks on Google's full sign-in flow** (P3, Script.Jint and Layout): the memory limit stops
   `boq-identity` under the Firefox identity, and one style and layout task takes 7.5 s. Expected effect: Google's full flow
   loads with the Firefox mask.
7. **CSP check of `data:` images on the Cloudflare challenge page** (P3, Security; #1404, **done: the engine is right**):
   the page's policy (header and `<meta>` alike) is `default-src 'none'; … style-src 'unsafe-inline'; img-src 'self'
   https://challenges.cloudflare.com; …`: it allows no `data:` image (CSP 3, "does url match source list": `'self'` and host
   sources never match `data:`, only a `data:` scheme source or `*`-free `default-src data:` would). The only `data:` image of
   the page is the CSS `background-image: url("data:image/svg+xml;base64,…")` of `#challenge-error-text`, an element that
   exists only inside `<noscript>`. Playwright's Chromium on a local page with the same policy and style refuses the image too
   when the element is in the DOM (console: "Loading the image 'data:image/svg+xml;base64,…' violates the following Content
   Security Policy directive: \"img-src 'self' https://challenges.cloudflare.com\""), and does not load or log anything when
   the element sits inside `<noscript>`, because with scripting on `<noscript>` is raw text and no element matches the rule. So
   the difference is follow-up 1 (the engine builds the `<noscript>` content as elements), not the CSP check; with follow-up 1
   the engine's refusals disappear. A unit test (`The_cloudflare_challenge_policy_refuses_a_data_image_as_Chromium_does`)
   pins the matching. (Only the console wording differs: Chromium says "Loading the image … violates", the engine "Refused
   to load the image …"; out of scope.)
8. **`innerText`** (P3, Script.Jint bindings): the page texts the tool reads in the engine include the contents of
   `<script>` elements, so `innerText` behaves like `textContent`. Expected effect: scripts and tools that read visible text
   (and this report's evidence) see what Chromium sees.
