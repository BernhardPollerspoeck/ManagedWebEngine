# Bot checks and big-site sign-ins in ManagedWebEngine (#1389)

Which bot checks and sign-in pages of everyday use pass in ManagedWebEngine, and if not, why. No fix in these tickets; each
run ends with its prioritised follow-ups.

The newest section is reCAPTCHA's anchor frame of 2026-12-22 (#1453), which locates the silent stop of `recaptcha__en.js`
that the run below it (follow-up 2) names. Then the run of 2026-12-22 (#1454): the whole list after the six fixes of the epic, with an overview
before and now, the next cause of every site that does not pass, and the prioritised follow-ups. Below it are the runs of
2026-12-21 of the individual fixes: Turnstile and the Cloudflare challenge after Jint 4.11.0 (#1449), Microsoft's sign-in after
`document.createEvent` and the URL parts of links (#1517), the partial re-run for Google and Microsoft after the script limits
(#1450), the Cloudflare challenge after the `nonce` IDL attribute (#1447), the hCaptcha run (#1448), Google's lite sign-in form
(#1451) and GitHub's sign-in after the CSSOM core (#1452); then the re-run of 2026-12-17 (#1405); the first run of 2026-12-16
(#1389) follows them as "before".

**Why Chromium appears in this report.** Chromium is not part of ManagedWebEngine, and the engine does not use it. It is only
the yardstick of the measurement: the real-site tool (`tests/ManagedWebEngine.RealSites`) loads every page a second time in
Playwright's Chromium, a common browser, on the same machine, in the same network and at the same time. That separates the two
possible answers to "why does this check fail in ManagedWebEngine?": if a site also refuses Chromium, the site or the
environment is the reason (for example a headless browser in a data centre); if it lets Chromium through and not the engine,
the reason is in the engine, and the side-by-side screenshots and errors show where. The "Chromium" columns are therefore the
expected result, not a second product under test. Chromium is used only by this test tool, which runs locally and in the
nightly workflow; it is in no package and no host of the engine.

## reCAPTCHA's `'r3' of undefined` located (#1453, 2026-12-22)

`recaptcha-v2` of `tests/bot-checks.txt` (`--firefox-mask --settle-seconds 8`, Chromium for comparison), same release of
reCAPTCHA as on 2026-12-17 (`HzvUlBBhftrPtgXS-eyBM8Au`). Screens and `results.json` in
[bot-checks/2026-12-22-1453/](bot-checks/2026-12-22-1453/). Two causes, one after the other, both in Jint:

**1. Since Jint 4.11.0 `recaptcha__en.js` does not run at all.** On main before this ticket the page showed the form without
the widget frame, with **no** console message (on 2026-12-17, on Jint 4.6.2, the anchor frame was there). `grecaptcha` had
only `ready`; the script element got neither `load` nor `error`. The .NET exception: `ScriptPreparationException: Script
nesting exceeds maximum depth of 256 levels.` from `Jint.HoistingScope.ScriptWalker.Visit`, thrown by `Engine.PrepareScript`
(which prepares every function of the script eagerly, `AstAnalyzer` → `JintFunctionDefinition.BuildState`). The walker's
limit is a constant (`ScriptWalker.MaxDepth = 256`, no option) in every published Jint from 4.7.0 to 4.18.2; 4.6.2 has none.
Reduced case (no Google code): an expression of 300 nested additions, `var deep = ((((…1+1)+1)…+1);`. Plain parentheses or
300 nested functions are fine; binary, comma and call nesting count. Chrome runs such code.
- **Fixed in the engine (general)**: the realm turned the exception into no script error, so it left the script element's
  task unreported, and the element never fired `load`. It is now an uncaught error in the console (`Uncaught RangeError:
  Script nesting exceeds maximum depth of 256 levels.`, as V8 reports nesting too deep), and `load` fires as for any script
  that threw. Test: Core `ScriptExecutionTests.A_script_Jint_cannot_prepare_reports_an_error_and_still_fires_load`.
- **Not fixed**: the script still does not run. Jint has no option for the limit. A temporary experiment (not committed)
  ran a script that fails preparation unprepared (`Engine.Execute` on the text, functions prepared lazily when first
  called): then `recaptcha__en.js` runs, `grecaptcha.render` inserts the anchor frame, and the anchor frame stops at the
  second cause. Unprepared, a function nested deeper than 256 levels would still fail when it is first called, and the
  script's functions would lose their source text (`Function.prototype.toString`). The way out (fallback, a patched Jint, a
  fork, an upstream issue) is a decision for the CEO (ticket's open point).

**2. `'r3' of undefined`: a labeled `break` out of `try … finally` in Jint.** With the experiment above, the anchor frame
reports the old error, now with its stack (#1449):

```
Uncaught TypeError: Cannot read properties of undefined (reading 'r3')
    at E.22 (https://www.gstatic.com/recaptcha/releases/HzvUlBBhftrPtgXS-eyBM8Au/recaptcha__en.js:324:236)
    at call (…/recaptcha__en.js:717:309)
    at X6 (…/recaptcha__en.js:996:112)
    at u.init (…/recaptcha__en.js:1313:232)
    at call (…/recaptcha__en.js:66:108)
    at (anonymous) (…/recaptcha__en.js:1035:31)
    at recaptcha.anchor.Main.init (…/recaptcha__en.js:1564:498)
    at https://www.google.com/recaptcha/api2/anchor?…:2:7
```

At 717 the anchor decodes its configuration with the jspb deserializer `AK` (`J[0](42,100,SH,du)`) and hands the message to
`E[22]`, which reads `.r3` of it. `AK` returned `undefined`. Its body is
`a:{a=reader(u);try{Z=(e=new S,decode(e.r3,a),e);break a}catch(p){…}finally{free(b,a)}Z=void 0}return Z`. In Jint 4.6.2 to
4.15.3 the `break a` out of a `try` with a non-empty `finally` inside a labeled **block** (not a loop) leaves the whole
function with `undefined` instead of continuing after the block. Reduced case (no Google code):

```js
function f() { var z; a: { try { z = 1; break a; } finally { 0; } z = 'fell through'; } return 'end ' + z; }
f();   // spec and Chrome: "end 1"; Jint 4.6.2, 4.11.0, 4.12.0, 4.15.0, 4.15.3: undefined; Jint 4.16.0, 4.16.4, 4.17.0, 4.18.2: "end 1"
```

An empty `finally`, a `catch` without `finally` and a labeled loop are not affected. The bindings cannot work around it (no
binding is involved); a source rewrite of every labeled block with `try … finally` would be the only way short of Jint, and
it changes `break` and `continue` semantics around it. Jint 4.16.0 fixes it (checked against the published packages); the
upgrade is the CEO's decision (as for #1449). Ruled out again: user agent (same with the Firefox mask), network, frames,
bindings.

Result of the run (this branch, with the fix of 1. and without the experiment): the page shows the form without the widget
([engine](bot-checks/2026-12-22-1453/recaptcha-v2/engine.png), [Firefox mask](bot-checks/2026-12-22-1453/recaptcha-v2/engine-firefox.png),
[Chromium](bot-checks/2026-12-22-1453/recaptcha-v2/chromium.png); 0 iframes against Chromium's 3), the engine's console now names the cause (`Uncaught RangeError: Script nesting exceeds maximum depth of 256 levels.`),
Chromium shows the checkbox. The checkbox appears in the engine once both Jint causes are gone.

The own JavaScript engine (Script.IL, which is to replace Jint) has neither bug: both reduced cases (the labeled `break` and
an expression of 300 nested additions) give the spec's results there, test
`LanguageTests.The_two_Jint_bugs_of_recaptchas_anchor_frame_do_not_occur` of Script.IL. It does not run pages yet (no host
uses it), so reCAPTCHA in the engine waits for that or for a bridge on Jint.

**Decision (2026-12-26): no bridge on Jint.** The ticket ends with the causes named, the swallowed preparation error fixed and
the reduced cases as tests; Jint is not patched, forked or upgraded for it, since Script.IL replaces it. The ticket's goal (the
checkbox as in Chromium) is therefore not reached on Jint. **Re-check:** when pages run on Script.IL (epic "Script.IL löst Jint
ab"), run `recaptcha-v2` of `tests/bot-checks.txt` again; the anchor frame should then send `recaptcha-setup` and the checkbox
appear. This answers follow-up 2 of the run below (#1454), "why `recaptcha__en.js` never finishes".

## Re-run of 2026-12-22 after the six fixes of the epic (#1454)

Follow-up 10 of the re-run of 2026-12-17: the whole list of `tests/bot-checks.txt` again, after the `nonce` IDL attribute (#1447),
`style` on SVG elements (#1448), the BigInt fix with Jint 4.11.0 and the stack of uncaught errors (#1449), the script limits
(#1450), the paint order in flex and grid containers for Google's lite form (#1451) and the CSSOM core (#1452), and with the
`document.createEvent` and link URL parts of #1517 (all on main).

- Command: `dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- tests/bot-checks.txt artifacts/bot-checks --firefox-mask --settle-seconds 8`,
  in the agent container (2 cores) on this branch, Chromium 156.0.8078.4 headless; load event (timeout 30 s), 8 s to settle,
  no cookies kept, nothing clicked or typed, no account used (the test account question stays with the CEO, as the ticket
  says; every sign-in page was only looked at, none was filled). Took 4.8 min.
- Screenshots (engine, Firefox mask, Chromium) and `results.json`: [bot-checks/2026-12-22/](bot-checks/2026-12-22/). The
  Chromium columns are the yardstick only, see "Why Chromium appears in this report" above.
- "Before" is the first run of 2026-12-16 (#1389, section "First run" below) and, where it differs, the re-run of 2026-12-17
  (#1405); between them and today the per-fix runs of 2026-12-21 sit above.
- Diagnostics (temporary, not committed): local pages on `http://127.0.0.1:8765/` with the widget's public test site key
  (reCAPTCHA `6LeIxAcTAAAAAJcZVRqyHh71UMIEGNQ_MXjiZKhI`, Turnstile `1x00000000000000000000AA`) and an explicit `render`, run
  through the same tool in the engine and in Chromium; a wrapper logs with `console.error` the script and iframe insertions, the
  `message` events, the `load` and `error` events of scripts and the state of `grecaptcha` / `___grecaptcha_cfg` after 6 and
  10 s. A second page tests `postMessage` from the page into a cross-origin frame in a closed shadow root.

### Overview: before and now

States as in the first run: **passed** (the check or form works as in a browser; an interactive check only counts as passed when
its widget is drawn, nothing was clicked), **broken** (the widget or page does not come up), **challenge shown**.

| Site | Before (2026-12-16 / 2026-12-17), own | Before, Firefox mask | Now, engine (own) | Now, engine (Firefox mask) | Chromium now | Next cause (class) |
|---|---|---|---|---|---|---|
| [Cloudflare Turnstile](https://demo.turnstile.workers.dev/) | broken: no widget (iframe in a closed shadow root; then BigInt `TypeError`) | same | **broken**: loaded 3.4 s, 0 errors, no widget box, no "Success!" ([engine](bot-checks/2026-12-22/cloudflare-turnstile/engine.png)) | **broken**, same ([firefox](bot-checks/2026-12-22/cloudflare-turnstile/engine-firefox.png)) | passed, "Success!" ([chromium](bot-checks/2026-12-22/cloudflare-turnstile/chromium.png)) | the frame never gets to `translationInit`/`complete` after `requestExtraParams` (script error, silent) |
| [Cloudflare challenge](https://www.scrapingcourse.com/cloudflare-challenge) | broken: `<noscript>` text; then blank (CSP) | same | **challenge shown, then stops**: HTTP 403, "Performing security verification" and Ray ID as in Chromium, 2 errors ([engine](bot-checks/2026-12-22/cloudflare-challenge/engine.png)) | same ([firefox](bot-checks/2026-12-22/cloudflare-challenge/engine-firefox.png)) | challenge shown, 403, goes on to `challenges.cloudflare.com` ([chromium](bot-checks/2026-12-22/cloudflare-challenge/chromium.png)) | `TypeError` without a message in the orchestration script, cancelled `blob:` worker (script error) |
| [reCAPTCHA v2](https://www.google.com/recaptcha/api2/demo) | error page in the `<noscript>` fallback; then empty 308×82 frame, `'r3' of undefined` | fallback error page | **broken**: form, no checkbox, 0 errors, 0 iframes ([engine](bot-checks/2026-12-22/recaptcha-v2/engine.png)) | **broken**, same ([firefox](bot-checks/2026-12-22/recaptcha-v2/engine-firefox.png)) | passed, "I'm not a robot" ([chromium](bot-checks/2026-12-22/recaptcha-v2/chromium.png)) | `recaptcha__en.js` never finishes its start, silently (script error or limit, not visible) |
| [hCaptcha](https://accounts.hcaptcha.com/demo) | broken: "browser plugins … blocking" | same | **passed**: the "I am human" checkbox drawn, 0 errors ([engine](bot-checks/2026-12-22/hcaptcha/engine.png)) | **passed**, same ([firefox](bot-checks/2026-12-22/hcaptcha/engine-firefox.png)) | passed ([chromium](bot-checks/2026-12-22/hcaptcha/chromium.png)) | none for the widget; script time 9.5 s against 0.7 s (limit/performance) |
| [Google sign-in](https://accounts.google.com/ServiceLogin) | error page ("doesn't support JavaScript"); then `WebLiteSignIn` with two links painted | `GlifWebSignIn`, form drawn, memory stop | **passed**: `WebLiteSignIn`, card with logo, "Sign in", field, "Next", "Create account", 0 errors, 5.6 s ([engine](bot-checks/2026-12-22/google-signin/engine.png)) | **form drawn, load event missing**: `GlifWebSignIn`, "Loading" still in the text, no load event within 30 s, 0 errors ([firefox](bot-checks/2026-12-22/google-signin/engine-firefox.png)) | passed ([chromium](bot-checks/2026-12-22/google-signin/chromium.png)) | Firefox flow: script and style/layout time (limit/performance) |
| [Microsoft sign-in](https://login.microsoftonline.com/) | error page `/jsdisabled`; then blank (`RangeError`) | same | **passed**: identifier form and "Sign-in options" box, 0 errors, 9.4 s ([engine](bot-checks/2026-12-22/microsoft-signin/engine.png)) | **passed**: identifier form, no "Sign-in options" box, 0 errors, 7.4 s ([firefox](bot-checks/2026-12-22/microsoft-signin/engine-firefox.png)) | passed ([chromium](bot-checks/2026-12-22/microsoft-signin/chromium.png)) | script time 7.6 s against 0.1 s (limit/performance); hidden frames (1 document against 5) |
| [GitHub sign-in](https://github.com/login) | broken: `reportError`, `DocumentFragment`; then 7 errors (`insertRule`, …) | same | **form drawn, 3 uncaught errors**: no heading, no "Continue with Google/Apple", no passkey button, 11.5 s ([engine](bot-checks/2026-12-22/github-signin/engine.png)) | same, 3 errors, 11.6 s ([firefox](bot-checks/2026-12-22/github-signin/engine-firefox.png)) | passed ([chromium](bot-checks/2026-12-22/github-signin/chromium.png)) | `getElementsByName` missing (missing feature); `indexOf` of undefined (script error, unknown) |

Of the seven sites, **hCaptcha, Google (own identity) and Microsoft pass** (their widget or form is drawn without a script
error), Google with the Firefox mask passes except for the load event, GitHub shows its form with three script errors, and
**Turnstile, the Cloudflare challenge and reCAPTCHA do not**. Every failure is now inside the engine; no site refused it. The
number of passing sites (own identity) went from 0 of 7 on 2026-12-16 (all `<noscript>` error pages or broken widgets) to 3 of 7
(4 of 7 counting GitHub's form), and the Firefox mask no longer decides anything except the "Sign-in options" box of Microsoft
(which is now shown for the own identity and not for the mask: the reverse of 2026-12-21) and Google's flow.

**User agent.** Google serves the own identity the lite flow (`WebLiteSignIn`, drawn completely now, since #1451) and the mask the
full flow (`GlifWebSignIn`, which is also drawn, but its script and layout run 16 s and 32 s of tasks). No site's behaviour
depends on the user agent in a way that fails the engine. **TLS fingerprint.** Still not observed: every page again answered the
engine with the same HTTP status as Chromium (the challenge 403 to both) and the engine's request to `challenges.cloudflare.com`
that Chromium makes (the private access token request, HTTP 401) is not seen (no failed request to it; the tool does not list
successful ones), and the challenge script stops first, so Cloudflare has still not visibly judged the engine.

### Per site (2026-12-22)

Script: cumulative script time; long tasks: count (sum). Engine figures are own identity / Firefox mask.

| Site | Engine HTTP, load | Errors (engine) | Script (ms) | Long tasks | Chromium: load, script, long tasks |
|---|---|---|---|---|---|
| Turnstile | 200, 3.4 s / 3.1 s | 0 / 0 | 1777 / 1722 | 5 (3922 ms) / 5 (3981 ms) | 0.3 s, 32 ms, 0 |
| Cloudflare challenge | 403, 3.8 s / 4.2 s | 2 / 2 (1 uncaught, 1 console) | 3269 / 3883 | 5 (5342 ms) / 6 (6264 ms) | 0.6 s, 711 ms, 4 (545 ms); 3 documents |
| reCAPTCHA | 200, 4.2 s / 3.9 s | 0 / 0 | 1296 / 1233 | 4 (3248 ms) / 4 (3068 ms) | 0.6 s, 575 ms, 3 (373 ms); 3 iframes |
| hCaptcha | 200, 3.8 s / 3.9 s | 0 / 0 | 9554 / 9255 | 12 (12007 ms) / 12 (11667 ms); longest 2.6 s in `api.js` | 0.3 s, 739 ms, 5 (752 ms) |
| Google | 200, 5.6 s / timed out (30 s) | 0 / 0 | 1812 / 16196 | 6 (4801 ms) / 12 (32355 ms); longest 8.5 s style and layout (mask) | 0.3 s, 119 ms, 2 (136 ms) |
| Microsoft | 200, 9.4 s / 7.4 s | 0 / 0 | 7600 / 6521 | 25 (11438 ms) / 22 (10061 ms); longest 3.7 s in `ConvergedLogin_PCore` | 0.5 s, 98 ms, 0; 5 documents |
| GitHub | 200, 11.5 s / 11.6 s | 3 / 3 | 6209 / 6248 | 7 (9613 ms) / 8 (9786 ms); longest 4.0 s in `core-*.js` | 0.4 s, 206 ms, 3 (237 ms) |

### Next cause per site that does not pass, with the evidence

**Cloudflare Turnstile: script error (silent), after the transport was ruled out.** The challenge frame is created in the
widget's closed shadow root (as a child of a `DocumentFragment` first, as in Chromium), loads from `challenges.cloudflare.com`
and runs about 1.6 s of script without an error. Messages between frame and `api.js` in the diagnostic page, engine against
Chromium:

| Engine | Chromium |
|---|---|
| `food` 1 (a heartbeat of the frame), `init`, `requestExtraParams`, then only `food` 2 … 14 and `overrunBegin` | `init`, `requestExtraParams`, **`translationInit`**, `food` 1, **`complete`** (token "XXXX.DUMMY.TOKEN.XXXX") |

So the frame reaches `api.js` (its messages arrive), and `api.js` receives `requestExtraParams`; what is missing is the answer:
`api.js` answers it with an `extraParams` message that carries a fingerprint of the page (`wPr`: about 30 values from the
document, its `<meta>` and `<script>` counts, the widget's box, the viewport, `shadowRoot`, …), and the frame then sends
`translationInit`. Either `api.js` does not send it (one of the values throws or hangs without a visible error) or the frame
does not take it. The transport itself works: in a local test page `postMessage` from the page into a cross-origin frame in a
closed shadow root (directly and through a `DocumentFragment`) and the echo back arrive in the engine as in Chromium, as does
`message`'s `origin`. **Class: script error (silent).** An uncaught error in a message listener would show in the console; there
is none, so the next step is a trace of `api.js`'s handler (a first attempt with a patched local copy failed: `api.js` refuses to run
unless it comes from `challenges.cloudflare.com`, so the trace needs a host hook or a request rewrite, not a local copy).

**Cloudflare managed challenge: script error, then a worker cancelled.** The orchestration script loads and runs (the `nonce`
and the BigInt fixes work), the page shows "Performing security verification" with the Ray ID. Then one `Uncaught TypeError:`
**without a message**, from an obfuscated function (the names change per request; on this run `Bnb` ← `GR` ← `W` in
`…/orchestrate/chl_page/v1?ray=…:1:525986`, with the mask `PC` ← `mBb` ← `QX`), and "The worker blob:https://www.scrapingcourse.com/…
failed: The script execution was canceled." (Jint's cancellation: the page's worker was stopped while it ran; most likely a
consequence of the `TypeError`, not verified). The engine then commits 1 document and reports no failed request to
`challenges.cloudflare.com`; Chromium commits 3 documents, gets the 401 of its private access token request and one DNS
failure of `brunhild.challenges.cloudflare.com` (Chromium's own environment). **Class: script error.** A message-less
`TypeError` is thrown by something that is not Jint's own "x is not a function" (those carry text), so it is most likely an
error object created by a binding or by the page; the frame's position is in the table's stack, the next step is a first-chance
trace of the .NET stack at that throw (as #1449 did for the BigInt). Whether Cloudflare's checks or the TLS fingerprint let the
engine through cannot be judged before this script runs through.

**reCAPTCHA v2: script error or limit, silent.** The page's `api.js` runs (`___grecaptcha_cfg` has `render`, `onload`, `anchor-ms`
and `execute-ms` from it) and inserts `recaptcha__en.js`. In Chromium that script runs, fires its `load` event, calls the
page's `onload` callback, adds `gor`, `es`, `count`, `clients`, … to the configuration and renders the anchor frame (`api2/anchor`)
and the challenge frame (`api2/bframe`). In the engine the script runs for about 1.2 s of script time, but its `load` event never
comes (nor an `error` event), `grecaptcha` has only `ready` (not `render`, `reset`, `execute`), the configuration stays at the four
keys, the `onload` callback is never called after 10 s, and neither a console error nor an uncaught error is reported. Dynamic
scripts' `load` events do work in the engine (checked on a local page), so the script did not end normally. The earlier `'r3' of
undefined` is gone (it came out of the anchor frame, which is not created now). Unhandled promise rejections are not reported
by the engine (see 2026-12-21), so a rejected promise inside the script would stay invisible. **Class: script error or limit,
not visible.** The next step is to report unhandled rejections and, with them, find where `recaptcha__en.js` stops.

**GitHub sign-in: missing feature and script errors.** The form is drawn (username, password, "Sign in", "Create an account",
footer; similarity 0.92); the heading "Sign in to GitHub", the logo, "Continue with Google/Apple" and "Sign in with a passkey"
(all in Chromium) are not. Three uncaught errors, in this order:
1. `TypeError: Property 'getElementsByName' of object is not a function` at `core-*.js:150:2637`, called from an event
   dispatch: **missing feature**, `Document.getElementsByName` does not exist in the engine (only `getElementsByTagName`,
   `getElementsByClassName`; not in `src/`).
2. and 3. `TypeError: Cannot read property 'indexOf' of undefined` twice at `app-runtime-*.js:2:70273` (`T` ← `w` ← `w`), as in
   2026-12-21 (the three `indexOf` errors of 2026-12-17 became these two); the value that is undefined is not known. **Class:
   script error, unknown cause** (the React parts that draw the missing elements are the most likely place where it breaks).
4. Script time 6.2 s against 0.2 s and the longest task 4.0 s in `core-*.js` (**limit/performance**).

**Smaller remainders of sites that pass.**
- *Microsoft*: the Next button's right edge sits at the box's outer edge (about 44 px further right than in Chromium, see the
  screenshot; a layout difference, unchanged from #1517). The page's script takes 7.6 s (0.1 s in Chromium), so the form comes
  after 9.4 s. Chromium commits 4 more documents (hidden frames); the engine none, without an error. The "Sign-in options" box
  comes up with the own identity and not with the Firefox mask now, the reverse of 2026-12-21; why the page chooses so is
  open (user agent or a flag of the page).
- *Google, own identity*: the card is drawn as in Chromium (similarity about 100 %).
- *Google, Firefox mask*: 12 long tasks (32 s), the longest 8.5 s of style and layout (epic "Inkrementelles Layout") and 8.2 s
  of script; the load event came after the 30 s limit of the tool (20.6 s on 2026-12-21; the runs share a 2-core container, so
  the number varies). The `length` of `undefined` error of `AccountsSignInUi` is not reported in this run, most likely because
  the script did not get as far; do not count it as fixed.
- *hCaptcha*: the widget is drawn in both identities; the page's script runs 9.3–9.6 s (0.7 s in Chromium) in 12 long tasks, the
  longest 2.6 s in `api.js`.

### Classified causes (2026-12-22)

| Cause class | Sites | Evidence |
|---|---|---|
| Script error, silent | Turnstile; reCAPTCHA | Turnstile: the frame's `translationInit` and `complete` never come after `requestExtraParams`, no error, transport proven; reCAPTCHA: `recaptcha__en.js` never fires `load`, `grecaptcha` has only `ready`, no error |
| Script error with message | Cloudflare challenge; GitHub | message-less `TypeError` and a cancelled worker; `indexOf` of undefined twice |
| Missing feature | GitHub | `Document.getElementsByName` |
| Limit (time, not memory) | Google (mask), hCaptcha, Microsoft, GitHub | script 6–16 s against 0.1–0.7 s in Chromium; one task of 8.5 s style and layout; no memory or call stack stop in any site (#1450's limits no longer fire) |
| User agent | none that fails the engine | Google's flow differs by identity, both are drawn |
| TLS | none observed | same HTTP status as Chromium everywhere; Cloudflare's judgement not reached yet |
| Fixed since 2026-12-17 | `nonce` (#1447), SVG `style` and `Image` (#1448), BigInt in compound assignments (#1449), call stack and memory (#1450), Google's lite form (#1451), `insertRule` (#1452), `createEvent`/link parts (#1517) | hCaptcha, Google and Microsoft pass; the Cloudflare challenge's orchestration script runs; Turnstile and the challenge no longer end in an error of the frame |

### Proposed follow-up tickets (prioritised, 2026-12-22)

1. **Report unhandled promise rejections to the console** (P1, Core/Script.Jint, diagnostics, small): the engine reports uncaught
   errors with their stack but not "Uncaught (in promise)"; async challenge code (reCAPTCHA, Turnstile, Cloudflare) hides its
   errors there. Also a script that is stopped by a limit or by `terminate` should say so in the console. Expected effect: the
   three silent failures get a message, and the next causes below become findable.
2. **reCAPTCHA: why `recaptcha__en.js` never finishes** (P1, Script.Jint/Core, M; after 1): trace what the script waits for or
   where it stops (first-chance trace as #1449). Expected effect: the anchor and challenge frames get created and the checkbox is
   drawn.
3. **Turnstile: the answer to `requestExtraParams`** (P1, Script.Jint/Core, M; after 1): find why the frame never sends
   `translationInit`/`complete` (the page's `extraParams` message with its fingerprint values, or its handling in the frame);
   `postMessage` between page and frame in a closed shadow root works. Expected effect: Turnstile's "Success!".
4. **Cloudflare challenge: the message-less `TypeError` and the cancelled worker** (P1, Script.Jint, M): locate the throw
   (stack of the .NET exception), fix its cause, check that the worker survives. Expected effect: the challenge goes on to
   `challenges.cloudflare.com`; then, and only then, Cloudflare's and the TLS fingerprint's verdict on the engine can be read.
5. **`Document.getElementsByName`** (P2, Script.Jint bindings, small) and **GitHub's `indexOf` of undefined** (P2, M, a
   diagnostic first: which value is undefined at `app-runtime-*.js:2:70273`). Expected effect: GitHub's heading, social
   buttons and passkey button come up; the form's scripts run without errors.
6. **Script time and long tasks** (P2, Script.IL epic and "Inkrementelles Layout", L): 6–16 s of script on hCaptcha, Microsoft,
   GitHub and Google's full flow, against 0.1–0.7 s in Chromium, and an 8.5 s style and layout task; Google's full flow no
   longer finishes within 30 s on a 2-core machine. Expected effect: sign-in pages usable in about 1 s, no load timeouts.
7. **Microsoft: hidden frames, "Sign-in options" and the Next button's edge** (P3, Core/Layout, M): the 4 documents Chromium
   commits (session and desktop SSO probes) are not committed in the engine without a message; the Next button ends 44 px too
   far right. Expected effect: closer to Chromium; no blocker.
8. **Re-run after 1 to 7** (P3, tests): the same list and diagnostics; then Cloudflare's verdict, the TLS question and, if the
   CEO decides so and names a test account, how far a sign-in goes to the password step (not part of this ticket).

## Turnstile's BigInt error located (#1449, 2026-12-21)

Uncaught errors now carry their stack in the console line (Core's `ScriptRunner`, the host's `ConsoleMessage`, the inspector's
console and the RealSites results). With it, the run of `cloudflare-turnstile` shows where the challenge frame stops:

```
Uncaught TypeError: Cannot convert a BigInt value to a number
    at (anonymous) (https://challenges.cloudflare.com/cdn-cgi/challenge-platform/h/g/turnstile/f/av0/rch/…/normal?lang=auto:1:83718)
    at (anonymous) (…/normal?lang=auto:1:49467)
    at …/normal?lang=auto:1:7499
```

The top frame is the page's own code, so the throw comes from the script engine, not from a binding. A temporary first-chance
trace of the .NET stack (not committed) showed `JintAssignmentExpression.EvaluateInternal` → `TypeConverter.ToInt32`: a
**compound bitwise or shift assignment on BigInts** in Jint itself. Reduced case (no Cloudflare code):

```js
let x = 6n; x &= 3n;   // spec: 2n; Jint 4.6.2: TypeError: Cannot convert a BigInt value to a number
```

`&=`, `|=`, `^=`, `<<=` and `>>=` throw on BigInts in Jint 4.6.2 (variables, properties and elements alike); the plain
operators (`6n & 3n`) work. Checked against the published Jint packages: 4.6.3, 4.6.4, 4.7.1, 4.9.0 and 4.9.3 still throw, 4.10.0,
4.11.0, 4.12.0, 4.15.0 and 4.18.2 give the spec's results. Our bindings cannot work around it (the operator never reaches them).

**Fix: Jint 4.11.0.** The CEO chose the smallest upgrade with the fix, 4.10.0. 4.10.0 and 4.10.1 have a regression of their own:
an arrow function made in a setter that is defined inside a `for (const name of …)` loop sees the last iteration's `name`, so
the `on…` handler properties of WebSocket and XMLHttpRequest called the wrong handler (`onclose` for `open`; nine Core tests
failed). 4.11.0 fixes both and is the engine's Jint now. 4.11.0 no longer fills `import.meta.url` itself (it leaves
HTML's "HostGetImportMetaProperties" to the host; the Blazor app's `dotnet.js` stopped on it), so the engine's Jint host gives it. The reduced case is the Core test
`ScriptExecutionTests.Compound_bitwise_and_shift_assignments_work_on_BigInts`: its BigInts come from a `DataView` and the
script has no BigInt literal and no "BigInt", so #1447's rewrite (below) leaves it alone and it checks Jint itself (red on
4.6.2 also with that rewrite in place, green on 4.11.0); no upstream issue
is needed, as Jint has fixed it. Meanwhile #1447 worked around the same bug on Jint 4.6.2 with `BigIntAssignmentRewriter` (a
rewrite in scripts that mention BigInt); with Jint 4.11.0 it is no longer needed and can go in a ticket of its own.

The Jint 4.6.2 workarounds on 4.11.0 (checked with their smallest examples): the async resume bug and the self-delegating
`yield*` of #1258 (`AsyncResumeRewriter`) no longer occur, so that rewrite can go in a ticket of its own; `bind` of a bound
function (`BoundFunctionBind`) still throws "Bind must be called on a function" and stays.

test262 (Jint, same data, same skip lists: 1234 by feature, 121 Atomics/agent): Jint 4.6.2 44815 of 46342, Jint 4.11.0
**46244 of 46342** (+1429; `baseline.txt` was still 44859 of 46373 from #1188). 1434 tests pass that failed before; 5 pass on 4.6.2
and fail on 4.11.0: `built-ins/Array/S15.4_A1.1_T10.js` (non-strict mode hits the runner's memory limit) and the four
`built-ins/TypedArray/prototype/with/{,BigInt/}{index,value}-coercion-shrinks.js` (an `ArgumentException` inside Jint when the
array shrinks during the coercion). After merging main with the script limits of #1450, the per-test baseline (#1499) on Jint 4.11.0 is
**46251 of 46342**: `S15.4_A1.1_T10.js` passes again, the four `TypedArray.prototype.with` tests stay the only ones that
leave `baseline-passed.txt`, 1440 join it.

### Re-run after Jint 4.11.0 (2026-12-21)

`cloudflare-turnstile` and `cloudflare-challenge` of `tests/bot-checks.txt`, same command and settings as on 2026-12-17
(`--firefox-mask --settle-seconds 8`, Chromium for comparison), on this branch merged with main (so with the `nonce` IDL
attribute of #1447, next section). First screens and `results.json` in [bot-checks/2026-12-21-jint/](bot-checks/2026-12-21-jint/).

| Site | ManagedWebEngine | Firefox mask | Chromium |
|---|---|---|---|
| Cloudflare Turnstile | [loaded](bot-checks/2026-12-21-jint/cloudflare-turnstile/engine.png), 0 errors; no widget box | [loaded](bot-checks/2026-12-21-jint/cloudflare-turnstile/engine-firefox.png), 0 errors; no widget box | [loaded](bot-checks/2026-12-21-jint/cloudflare-turnstile/chromium.png), "Success!" |
| Cloudflare challenge | [HTTP 403, "Performing security verification"](bot-checks/2026-12-21-jint/cloudflare-challenge/engine.png), 1 uncaught error, 1 console error | [same](bot-checks/2026-12-21-jint/cloudflare-challenge/engine-firefox.png) | [HTTP 403](bot-checks/2026-12-21-jint/cloudflare-challenge/chromium.png) |

Console of the engine (both identities): Turnstile none (before: the uncaught BigInt `TypeError`). The challenge: the
`TypeError` without a message of #1447's run, now with its stack (the frames' names change per request), and "The worker
blob:https://www.scrapingcourse.com/… failed: The script execution was canceled.":

```
Uncaught TypeError: 
    at tr (https://www.scrapingcourse.com/cdn-cgi/challenge-platform/h/g/orchestrate/chl_page/v1?ray=…:1:484531)
    at sob (…/orchestrate/chl_page/v1?ray=…:3:104846)
    at a5 (…/orchestrate/chl_page/v1?ray=…:1:527933)
```

What comes next:
- **Turnstile**: the challenge frame's script now runs to its end without an error (about 2.1 s of script, the longest task
  3.2–3.8 s), but the widget's box is still not drawn and nothing says "Success!". The next layer has no console message; a
  diagnostic of the widget frame (its box, `postMessage` between the frame and `api.js`, which APIs the challenge script
  reads) is the follow-up.
- **Cloudflare challenge**: "Performing security verification" as in #1447's run; the next causes are the message-less
  `TypeError`, whose position the stack now gives, and the cancelled `blob:` worker.
- **Stack of an uncaught promise rejection**: only errors of scripts, listeners, timers, microtasks and observers carry a
  stack now. "Uncaught (in promise)" (the console's evaluation of a promise that rejects) still has none, and the engine does
  not yet report a page's unhandled rejections to the console at all; asynchronous challenge code would need both.
## Microsoft after `document.createEvent` and the URL parts of links (#1517), 2026-12-21

The open layer (4) of Microsoft's sign-in in #1450's re-run: `document.createEvent` with `Event.prototype.initEvent` (Knockout's
`triggerEvent` threw "Browser doesn't support triggering events") and the URL parts of `<a>` and `<area>` (HTMLHyperlinkElementUtils;
the page's `extractOriginFromUrl` made "undefined//undefined" of them as its `postMessage` target), contracts.md 9.126. Same
tool and options as below, `dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- <list> <folder> --firefox-mask
--settle-seconds 8`, with the Microsoft line of `tests/bot-checks.txt` only, on this ticket's branch merged with #1450's (the
recursion limit, `new Image()` and `document.domain` are in #1450, which was not merged to main yet), Chromium 156.0.8078.4.

| Site | Screenshots | Engine (own) | Engine (Firefox mask) | Chromium |
|---|---|---|---|---|
| Microsoft | [engine](bot-checks/2026-12-21-1517/microsoft-signin/engine.png), [firefox](bot-checks/2026-12-21-1517/microsoft-signin/engine-firefox.png), [chromium](bot-checks/2026-12-21-1517/microsoft-signin/chromium.png) | loaded in 10.3 s, 0 errors, 0 failed requests; **the identifier form**: "Sign in", the field "Email, phone, or Skype", "No account? Create one!", "Can't access your account?", Next; no "Sign-in options" box; 1 document | loaded in 10.7 s, 0 errors; the identifier form **and** the "Sign-in options" box (Continue with Google, Continue with Apple), as in Chromium; 1 document | loaded in 1.0 s, 0 errors; form and "Sign-in options"; 5 documents |

**What is left.** (1) Chromium commits four more documents (most likely the hidden frames of the session and desktop SSO probes,
`desktopSsoConfig`); the engine commits none of them and shows no error about them: the next candidate. (2) With its own identity
the engine shows no "Sign-in options" box, with the Firefox mask it does; whether the page decides that by the user agent or by
the missing frames is open. (3) The page's scripts take about 9.6 s in the engine against 0.4 s in Chromium (the longest task
4.9 s in `ConvergedLogin_PCore`), so the form comes about 10 s after the start. (4) The Next button ends at the box's outer right edge
instead of its content edge, about 44 px further right than in Chromium (a layout difference, not looked into).

## Re-run of 2026-12-21 for Google and Microsoft after the script limits (#1450)

Follow-ups 5 and 6 of the re-run of 2026-12-17 below: deep recursion is now a RangeError the page catches (Jint's stack guard
and an own stack check before every statement, 16 MB engine thread stack, about 15,000 simple calls), and the memory limit
counts the memory a script holds instead of every byte it allocated (contracts.md 9.123). **What Jint's memory limit measured**:
Jint's `LimitMemory` compared `GC.GetAllocatedBytesForCurrentThread()` with its value at the constraint's reset (every
evaluation and host call into script), so all allocations of one evaluation, garbage included, counted against the 256 MB; a big
page that only churns (Google's identifier page) was stopped although it held far less. The new limit (`ScriptMemoryLimit`)
estimates the held memory as Script.IL does (heap growth after each garbage collection, at most the thread's own allocations,
plus the allocations since; a full collection confirms it before the stop). Same tool and options as below:
`dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- <list> <folder> --firefox-mask --settle-seconds 8`, with a
list of the two sign-in lines of `tests/bot-checks.txt`. Screenshots and the table below from the last of three runs that day
(after `new Image()` and `document.domain`); what the earlier runs showed is in the text.

| Site | Screenshots | Engine (own) | Engine (Firefox mask) | Chromium |
|---|---|---|---|---|
| Google | [engine](bot-checks/2026-12-21-1450/google-signin/engine.png), [firefox](bot-checks/2026-12-21-1450/google-signin/engine-firefox.png), [chromium](bot-checks/2026-12-21-1450/google-signin/chromium.png) | loaded in 7.3 s, 0 errors; `WebLiteSignIn`, text "Sign in Use your Google Account Email or phone …" (painting of the lite form: follow-up 4 below, not this ticket) | loaded in 20.6 s, `GlifWebSignIn`, the identifier form drawn completely; **no memory limit stop any more** (in all three runs); console: `Uncaught TypeError: Cannot read property 'length' of undefined` (1 error); longest task 8.3 s style and layout (epic "Inkrementelles Layout") | loaded in 0.3 s, 0 errors |
| Microsoft | [engine](bot-checks/2026-12-21-1450/microsoft-signin/engine.png), [firefox](bot-checks/2026-12-21-1450/microsoft-signin/engine-firefox.png), [chromium](bot-checks/2026-12-21-1450/microsoft-signin/chromium.png) | loaded in 7.0 s; the body is shown (it stayed hidden before) with the page's "Trying to sign you in" step; console: 2 × `SyntaxError: Failed to execute 'postMessage' on 'Window': Invalid target origin 'undefined//undefined'`, 1 × `Unable to process binding "withProperties" … "hasFocusEx" … Message: Browser doesn't support triggering events` | loaded in 6.8 s, "Trying to sign you in", 2 × `Unable to process binding "template" … "hasFocus" … Browser doesn't support triggering events` | loaded in 0.5 s, 0 errors, the identifier form ("No account? Create one!", sign-in options), 5 documents |

**Microsoft, layer by layer.** (1) `getStackSize` now runs through: the page's recursion ends in a caught RangeError (a probe in
the loaded page reaches 16,242 frames). (2) The next layer was `ReferenceError: … Image is not defined` (twice, in the
background image binding): `new Image()` added. (3) Then no script error was left, but the page showed its own "Something went
wrong and we can't sign you in right now. Please try again later." Both browsers get the same server answer (`$Config.sErrorCode`
50058, a silent sign-in found no signed-in user; the same for Chromium's user agent and the engine's, fetched with curl), so the
server was not the reason: `ConvergedLogin_PCore` writes a test cookie for `document.domain.split(".")` inside a `try` whose
`catch` sets `iLoginMode` to `GenericError` (the probe read 5 instead of the server's 121), and the engine had no
`document.domain`: added here first, merged with the same getter of #1452 (the origin's host; its setter checks the value as Chrome does and changes nothing). (4) Now the page goes on to its
"Trying to sign you in" step and stops at two more missing DOM APIs, **not done in #1450** (follow-up): `document.createEvent`
with `Event.prototype.initEvent` (Knockout's `triggerEvent` throws "Browser doesn't support triggering events" without them; the
DOM's `Event` has no way to change type, bubbles and cancelable after construction), and the URL parts of `<a>` elements
(HTMLHyperlinkElementUtils: `origin`, `protocol`, `hostname`, `port`, …), from which the page computes the target origin of its
`postMessage` calls ("undefined//undefined"). Whether the identifier form comes after them is open; Chromium also loads four more
documents (most likely the hidden frames of the session and desktop SSO probes, `desktopSsoConfig`).

**Google, the remaining `TypeError`.** It is the same `length` of `undefined` in `AccountsSignInUi` as on 2026-12-17; there it
was taken for a follow-up of the memory stop, which is gone now, so it has a cause of its own (follow-up 5 below, its error part).

## Cloudflare managed challenge after the `nonce` IDL attribute (#1447), 2026-12-21

Follow-up 1 of the re-run of 2026-12-17 below. The engine now has the element's cryptographic nonce (HTML
`[[CryptographicNonce]]`): the `nonce` content attribute sets it, `HTMLElement.nonce` and `SVGElement.nonce` read and write
it, a clone keeps it, nonce hiding empties the content attribute under a header policy, and every CSP check of Core (inline
and external scripts, after redirects, inline and `<link>` style sheets, styles in shadow trees, module imports, which inherit
the importing script's nonce) reads it instead of the content attribute.

- Command: `dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- <list> <out> --settle-seconds 8` with a list
  holding only the `cloudflare-challenge` line of `tests/bot-checks.txt` (Chromium 156.0.8078.4 headless). Screens and
  `results.json` in [bot-checks/2026-12-21/](bot-checks/2026-12-21/).
- **Past the CSP refusal.** No "Refused to load the script" any more: the orchestration script
  `/cdn-cgi/challenge-platform/h/g/orchestrate/chl_page/v1?ray=…` loads and runs.
- **Then a Jint bug, worked around.** The script next stopped with `Uncaught TypeError: Cannot convert a BigInt value to a
  number` (page blank): Jint 4.6.2 throws on the compound assignments `|=`, `^=`, `&=`, `<<=` and `>>=` with BigInts
  (`HU[346656225^_0x9cc057]>>=eL`, the obfuscated names change per request), while `x >> y` works. `BigIntAssignmentRewriter`
  in Script.Jint rewrites them to `x=x>>(y)` in scripts that mention BigInt (same kind of workaround as `AsyncResumeRewriter`).
  This is probably also the Turnstile frame's error (follow-up 3 of the re-run below); not re-run here.
- **What happens next.** The engine shows "Performing security verification" with the Ray ID, as Chromium does. The challenge
  then goes on: one `Uncaught TypeError:` without a message, and a worker of a `blob:` URL that is cancelled ("The script
  execution was canceled"); no iframe and no request to `challenges.cloudflare.com` yet, where Chromium goes on to
  `challenges.cloudflare.com` (HTTP 401 for its private access token). So Cloudflare has not decided about the engine yet; TLS
  and fingerprint still cannot be judged. Next causes: the empty TypeError and the cancelled worker.

| ManagedWebEngine | Chromium |
|---|---|
| ![cloudflare-challenge in ManagedWebEngine](bot-checks/2026-12-21/cloudflare-challenge/engine.png) | ![cloudflare-challenge in Chromium](bot-checks/2026-12-21/cloudflare-challenge/chromium.png) |

## hCaptcha after `style` on SVG elements (#1448, 2026-12-21)

Follow-ups 2 and 8 of the re-run below: `SVGElement.style` and `dataset`, `SVGSVGElement.createSVGRect()`, `document.scripts`
and the iframe IDL attributes `allow`, `frameBorder` and `scrolling` (an `allow` set by script reaches the frame's Permissions
Policy). Only hCaptcha was run again.

- Command: the line `hcaptcha` of [tests/bot-checks.txt](../../tests/bot-checks.txt) in a list of its own,
  `dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- <list> artifacts/bot-checks --firefox-mask --settle-seconds 8`,
  in the agent container on the ticket branch, Chromium 156.0.8078.4 headless. Load event, 8 s to settle; nothing clicked or typed.
- Screens: [engine](bot-checks/2026-12-21/hcaptcha/engine.png), [firefox](bot-checks/2026-12-21/hcaptcha/engine-firefox.png),
  [chromium](bot-checks/2026-12-21/hcaptcha/chromium.png).

| | ManagedWebEngine | Firefox mask | Chromium |
|---|---|---|---|
| Load | 200, 4.3 s | 200, 4.1 s | 200, 0.3 s |
| What it shows | the form, an empty space where the widget goes | same | the "I am human" checkbox |
| Console errors | none | none | none |
| Uncaught script errors | `ReferenceError: Image is not defined` (twice) | same | none |
| Failed requests | `favicon.ico` 404 | same | `logo.png` aborted |
| Script, long tasks | 5933 ms; 6 (8130 ms), longest 1844 ms in `api.js` | 5965 ms; 6 (8326 ms) | 904 ms; 6 (990 ms) |

What hCaptcha shows now: the message "Your browser plugins or privacy policies are blocking the hCaptcha service" is gone,
so `hcaptcha.render` no longer throws in the widget's constructor. The widget is still not drawn: where Chromium shows the
checkbox, the engine leaves the space empty, and the page's script throws `ReferenceError: Image is not defined` twice. The
`Image` constructor (HTML's legacy factory `new Image()` for `HTMLImageElement`) is missing in the engine; it is the next layer
to look at. The long script time is unchanged.

## Google's lite sign-in form painted (#1451, 2026-12-21)

Follow-up 4 of the re-run below. **Cause: paint order in flex and grid containers (Layout).** The identifier page
(`WebLiteSignIn`) is a flex container (`.BDEI9`, `position: relative`) whose first child is an absolute white layer over the
whole container (`.yamFqe { position: absolute; inset: 0; background: #fff }`), followed by the card (`.Ha17qf`,
`position: relative`). Both paint in the z-index 0 layer in tree order, so the card belongs above the layer. The flex and
grid layouts appended absolutely positioned children after all items, and the stacking walk takes the fragment order as tree
order: the layer painted over the card, and only the two links (`position: relative; z-index: 1`) showed. Scripts play no
part: the page with every script removed showed the same. Fixed generally: the children of a flex or grid container are
kept in the order-modified document order, absolute children counted as `order: 0` (CSS Flexbox 1 §5.4). Reduced cases:
`StackingContextTests` (flex and grid) and the reference page `tests/reference-pages/stacking/flex-absolute-layer.html`.

| Before | Engine (own identity) | Chromium |
| --- | --- | --- |
| [engine-before](bot-checks/2026-12-21/google-signin/engine-before.png) | [engine](bot-checks/2026-12-21/google-signin/engine.png) | [chromium](bot-checks/2026-12-21/google-signin/chromium.png) |

Regression check (local, before and after the fix on the same machine): WPT reftests of `css/css-flexbox/` and
`css/css-grid/` 719 → 720 of 2642 (`css/css-flexbox/flexbox-paint-ordering-003.html` now passes, none fails that passed,
the same 7 timeouts); the whole WPT reftest suite 4598 → 4599 of 11209 (`baseline.txt` updated from 4572, which was stale; the other flips between the two full runs were timing-dependent tests that pass again alone or fail the same way before); the render
comparison of all 131 reference pages: none changed by the fix (`webgpu/cube` and `webgpu/triangle` differ from their
references the same way before and after, there is no WebGPU adapter in the container). `css-position` is not vendored.

Left over, small: the card sits at the top instead of centred (the container's growing `::before` and `::after` with
`min-height: 100vh`), it is taller than in Chromium, and the field's label sits a few pixels off.

## GitHub sign-in after the CSSOM core (#1452, 2026-12-21)

Follow-up 9 below: `https://github.com/login` alone from `tests/bot-checks.txt`, with the CSSOM core of #1452
(`document.styleSheets`, `CSSStyleSheet.insertRule` and the rule classes, `document.domain`), run as
`dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- <github line> <folder> --settle-seconds 8` (engine
identity only; Chromium 156.0.8078.4 for comparison). The first screens and `results.json` of this run are in
[bot-checks/2026-12-21/](bot-checks/2026-12-21/): [engine](bot-checks/2026-12-21/github-signin/engine.png),
[chromium](bot-checks/2026-12-21/github-signin/chromium.png).

| | ManagedWebEngine | Chromium |
|---|---|---|
| Result | loaded in 14.3 s, form drawn (username, password, "Sign in", "Create an account", footer); no logo and no "Sign in to GitHub" heading, no "Continue with Google/Apple" and no passkey button; similarity 0.92 | loaded in 0.5 s, 0 errors |
| Console (uncaught script errors, in this order) | `Uncaught TypeError: Property 'i' of object is not a function`; `Uncaught TypeError: Property 'n' of object is not a function`; 2 × `Uncaught TypeError: Cannot read property 'indexOf' of undefined`; no console errors, no failed requests | none |
| Script time | 6.4 s of script, 11 long tasks (the longest 4.6 s in `core-*.js`) | 0.2 s |

Before (2026-12-17): 7 errors. Gone: `insertRule` not a function (the CSSOM core), "Unable to get document domain" (the
`document.domain` getter) and one of the three `indexOf` of undefined, which was a follow-up error of the failed
`insertRule`. Re-assessed: the `'i'`/`'n'` not a function errors and the two other `indexOf` errors stay with the CSSOM in
place, so they are not follow-up errors of the missing CSSOM; their cause is still unknown (the missing React parts, the
passkey and the social sign-in buttons, are most likely where they break) and stays open as before.

## Re-run of 2026-12-17 after `<noscript>` and iframes in shadow trees (#1405)

Follow-ups 4 and 5 of the first run below: the same list after #1400 (`<noscript>` is raw text with scripting on) and #1401
(iframes in shadow trees get their browsing context), and a diagnostic page per widget for reCAPTCHA and hCaptcha. The
section "First run of 2026-12-16" below is the first run (#1389), kept unchanged as "before".

### How it was measured

- Same command and settings as before, on main after #1400, #1401, #1402 and #1431 (Chromium 156.0.8078.4 headless):
  `dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- tests/bot-checks.txt artifacts/bot-checks --firefox-mask --settle-seconds 8`.
  Load event (timeout 30 s), 8 s to settle; no cookies kept, nothing clicked or typed, no account used.
- The first screens and `results.json` of this run are in [bot-checks/2026-12-17/](bot-checks/2026-12-17/); the files
  directly under [bot-checks/](bot-checks/) are the first run's.
- Widget diagnostics (temporary, not committed): a local page per widget on `http://127.0.0.1:8765/`, loaded through the same
  tool in the engine and in Chromium, with the widget's public test site key (reCAPTCHA `6LeIxAcTAAAAAJcZVRqyHh71UMIEGNQ_MXjiZKhI`,
  hCaptcha `10000000-ffff-ffff-ffff-000000000001`) and an explicit `render`. A wrapper script logs through `console.error`
  what `api.js` does: the APIs it feature-detects (typeof of about 45 globals and properties), `createElement` of iframes and
  scripts, every insertion of an iframe or script (`appendChild`, `insertBefore`, `append`, …), `attachShadow`, the iframes'
  `load` with their box and `contentWindow`, every `message` event, XHR and `fetch`, and the iframes every few seconds. For
  hCaptcha a second page traced every DOM method call and accessor of the prototypes `EventTarget` to `CSSStyleDeclaration`
  during `hcaptcha.render`. For the source of each error the tool's console line got the message's `Source:Line` in a local
  build (not committed).

### Overview: before and now

| Site | Before (2026-12-16), engine own / Firefox | Now, engine (own) | Now, engine (Firefox mask) | Chromium (headless) | Next cause |
|---|---|---|---|---|---|
| [Cloudflare Turnstile demo](https://demo.turnstile.workers.dev/) | broken: no widget (iframe in a closed shadow root without a browsing context) | broken: no widget; the challenge frame loads and its script stops with `TypeError: Cannot convert a BigInt value to a number` | same | passed ("Success!") | script engine: BigInt to number |
| [Cloudflare managed challenge](https://www.scrapingcourse.com/cloudflare-challenge) | broken: `<noscript>` text, challenge never runs | broken: blank page, title "Just a moment...", the challenge script is refused by CSP | same | challenge shown ("Performing security verification") | missing feature: the `nonce` IDL attribute |
| [reCAPTCHA v2 demo](https://www.google.com/recaptcha/api2/demo) | error page: `<noscript>` fallback ("upgrade to a supported browser" / "enable JavaScript") | broken: form with an empty 308×82 frame where the checkbox belongs; `TypeError: Cannot read property 'r3' of undefined` | same | passed (checkbox shown) | script error in the anchor frame (unknown, narrowed down) |
| [hCaptcha demo](https://accounts.hcaptcha.com/demo) | broken: "Your browser plugins or privacy policies are blocking the hCaptcha service" | same message | same | passed (checkbox shown) | missing web API: `style` of SVG elements |
| [Google sign-in](https://accounts.google.com/ServiceLogin) | error page: "Couldn't sign you in … doesn't support JavaScript" (`rhlk=js`) | broken: identifier page stays (`WebLiteSignIn`), only two links drawn (heading, field and buttons not painted); memory limit in this run, not in two re-runs | identifier form drawn completely (`GlifWebSignIn`); script stopped on the memory limit, `TypeError: Cannot read property 'length' of undefined`, 6.1 s style and layout task | passed (identifier form, `WebLiteSignIn`) | own: unknown, form not painted; Firefox: script limits (memory), script error; user agent decides whether the form shows |
| [Microsoft sign-in](https://login.microsoftonline.com/) | error page: `/jsdisabled` | broken: blank page on the authorize URL; `RangeError: Maximum call stack size exceeded` | same | passed ("Sign in" form) | script limits (call stack depth) |
| [GitHub sign-in](https://github.com/login) | broken: script errors (`reportError`, `DocumentFragment`; after #1402: `insertRule` and others) | form drawn, same 7 errors as after #1402 | same | passed (form) | missing CSSOM `insertRule`; unknown script errors |

`<noscript>` is solved everywhere: no site jumps to its "JavaScript off" page any more and no fallback is drawn (Google stays on
its identifier page, Microsoft on its authorize page, reCAPTCHA's demo no longer draws the `api/fallback` frame, the Cloudflare
page no longer shows "Enable JavaScript and cookies"). Iframes in shadow trees are solved for Turnstile: its frame now loads and
runs. Every site now stops one layer further, and in every case inside the engine (a missing API, a limit or a script error), not
at a refusal by the site.

**User agent**: it decides at Google. Google serves the own identity (as headless Chromium) its lite flow `WebLiteSignIn`, in
which the engine paints only two links of the identifier form, and the Firefox identity its full flow `GlifWebSignIn`, in which
the engine draws the complete identifier form (logo, "Sign in", the "Email or phone" field, "Create account", "Next"), although
that flow's script hits the memory limit and throws a `TypeError` (16 long tasks, 25.2 s, against 6 and 7.4 s). So with the
engine as it is, the Firefox mask is what makes Google's sign-in form appear. Every other site is in the same state with both
identities; the reCAPTCHA difference of the first run was the `<noscript>` fallback's text, which no longer shows. **TLS fingerprint**: again no site refused the engine before
or after its first document: every page answered with the same HTTP status as in Chromium (the managed challenge 403 to
both, the challenge page itself is served to the engine), and the Cloudflare challenge now fails in the engine's own CSP check,
before its script could send anything. So nothing in this list is decided by the TLS fingerprint so far; the Cloudflare
challenge is the first place where it could show once its script runs.

### Per site (2026-12-17)

Paths are below [bot-checks/2026-12-17/](bot-checks/2026-12-17/). Script: the cumulative script time in ms; long tasks: count
(sum). Engine figures are own identity / Firefox mask.

| Site | Screenshots | Engine HTTP, load | Script (ms) | Long tasks | Chromium load, script, long tasks |
|---|---|---|---|---|---|
| Turnstile | [engine](bot-checks/2026-12-17/cloudflare-turnstile/engine.png), [firefox](bot-checks/2026-12-17/cloudflare-turnstile/engine-firefox.png), [chromium](bot-checks/2026-12-17/cloudflare-turnstile/chromium.png) | 200, 4.4 s / 3.6 s | 1732 / 1583 | 6 (4648 ms) / 5 (3868 ms); 1482 ms in the challenge frame's script | 0.4 s, 27 ms, 0 |
| Cloudflare challenge | [engine](bot-checks/2026-12-17/cloudflare-challenge/engine.png), [firefox](bot-checks/2026-12-17/cloudflare-challenge/engine-firefox.png), [chromium](bot-checks/2026-12-17/cloudflare-challenge/chromium.png) | 403, 2.3 s / 2.5 s | 42 / 42 | 2 (1804 ms) / 1 (1926 ms) | 0.7 s, 692 ms, 4 (574 ms); 3 documents |
| reCAPTCHA v2 | [engine](bot-checks/2026-12-17/recaptcha-v2/engine.png), [firefox](bot-checks/2026-12-17/recaptcha-v2/engine-firefox.png), [chromium](bot-checks/2026-12-17/recaptcha-v2/chromium.png) | 200, 6.6 s / 6.6 s | 3239 / 3148 | 4 (5508 ms) / 5 (5397 ms); 1837 ms in the anchor frame's script | 0.6 s, 600 ms, 4 (424 ms); 3 iframes |
| hCaptcha | [engine](bot-checks/2026-12-17/hcaptcha/engine.png), [firefox](bot-checks/2026-12-17/hcaptcha/engine-firefox.png), [chromium](bot-checks/2026-12-17/hcaptcha/chromium.png) | 200, 3.8 s / 4.1 s | 2309 / 2660 | 4 (4186 ms) / 5 (4769 ms) | 0.3 s, 714 ms, 5 (752 ms); 2 iframes |
| Google | [engine](bot-checks/2026-12-17/google-signin/engine.png), [firefox](bot-checks/2026-12-17/google-signin/engine-firefox.png), [chromium](bot-checks/2026-12-17/google-signin/chromium.png) | 200, 8.4 s / 17.0 s | 4372 / 6124 | 6 (7419 ms) / 16 (25210 ms); longest 3992 ms script / 6126 ms style and layout | 0.3 s, 126 ms, 2 (161 ms) |
| Microsoft | [engine](bot-checks/2026-12-17/microsoft-signin/engine.png), [firefox](bot-checks/2026-12-17/microsoft-signin/engine-firefox.png), [chromium](bot-checks/2026-12-17/microsoft-signin/chromium.png) | 200, 4.2 s / 4.4 s | 1177 / 1203 | 4 (3164 ms) / 4 (3257 ms) | 0.5 s, 113 ms, 0; 5 documents |
| GitHub | [engine](bot-checks/2026-12-17/github-signin/engine.png), [firefox](bot-checks/2026-12-17/github-signin/engine-firefox.png), [chromium](bot-checks/2026-12-17/github-signin/chromium.png) | 200, 10.8 s / 10.7 s | 5624 / 5460 | 9 (9231 ms) / 8 (8976 ms); ~2.9 s in `core-….js` | 0.6 s, 196 ms, 2 (156 ms) |

**Cloudflare Turnstile.** As noted under #1401: the challenge iframe in the closed shadow root gets its browsing context,
loads from `challenges.cloudflare.com` and runs about 1.5 s of script, which stops with the uncaught
`TypeError: Cannot convert a BigInt value to a number` (same with both identities). The widget's box stays empty, so Turnstile
never gets to its check. Cause: **script error** in the script engine (a BigInt where a Number is expected; Jint throws where the
page's code does not expect a throw); which operation is not visible from the message.

**Cloudflare managed challenge.** The `<noscript>` text is gone; the page is blank. Its inline script (with the page's nonce)
creates the orchestration script as `var a = document.createElement('script'); a.nonce = '…'; a.src = '/cdn-cgi/challenge-platform/h/g/orchestrate/chl_page/v1?ray=…'`
and the engine refuses it twice: "Refused to load the script '…/orchestrate/chl_page/v1?ray=…' because it violates the following
Content Security Policy directive: "script-src 'nonce-…' 'unsafe-eval' https://challenges.cloudflare.com"". The page's policy
allows the script only through the nonce. The engine has no `nonce` IDL attribute (no `nonce` in the script bindings), so
`a.nonce = …` stays a plain JavaScript property, and the CSP check reads only the content attribute `nonce`
(`element.GetAttribute("nonce")` in `BrowsingContext`), which a script-created element does not have. Chromium loads the
script (its `nonce` IDL attribute sets the element's nonce) and shows "Performing security verification". Cause: **missing
feature** (HTML `HTMLOrSVGElement.nonce`, the element's nonce slot used by CSP). The earlier CSP refusals of `data:` images
(follow-up 7 below) are gone with #1400, as predicted. TLS and user agent still cannot be judged here: the challenge never
reaches Cloudflare.

**reCAPTCHA v2** (demo and diagnostic page alike). `api.js` and `recaptcha__en.js` load and run, `grecaptcha.render` returns
widget id 0 and inserts the anchor iframe (`/recaptcha/api2/anchor?…`); the page posts its own `recaptcha-setup` message. In the
engine the anchor frame loads 2–3 s after it is inserted (Chromium 0.4 s), gets a 308×82 box and a `contentWindow`, runs about 1.8 s of
script, and then stops with `Uncaught TypeError: Cannot read property 'r3' of undefined` at `recaptcha__en.js:324` (the error
comes after the frame's `load`, between the 3 s and 6 s checks, so it is the frame's copy of the script, not the page's). In
Chromium the anchor frame answers with `recaptcha-setup` from `https://www.google.com` at 0.7 s, after which the page inserts the
bframe (`/recaptcha/api2/bframe?…`) and a helper frame; in the engine no message comes from the frame, so the page never
inserts them. `r3` is the internal field of the obfuscated protobuf (jspb) message class; the code at line 324 reads it from a
message that is `undefined`, i.e. a decode step got no message. Result: **unknown, narrowed down** to a script error in the
anchor frame's protobuf decoding. Ruled out: the user agent (same with both identities and on the local page), the network (no
failed or refused request, no CSP message from the frame), frames (the anchor frame has its browsing context, box and
`contentWindow`; `postMessage` from the page works), and the feature probes (every one of the ~45 globals and properties `api.js`
could detect is there, `Promise`, `fetch`, `MutationObserver`, `IntersectionObserver`, `crypto.subtle`, `TextEncoder`,
`WebAssembly`, `Proxy`, storage, canvas and WebGL alike). Next step: the same wrapper inside the anchor frame (a copy of the
anchor page cannot run on another origin; it needs a script-engine hook for uncaught errors with a stack).

**hCaptcha** (demo and diagnostic page alike). `api.js` loads, calls the `onload` callback, `hcaptcha.render` creates the
checkbox iframe in a `DocumentFragment` and then returns `undefined` and draws "Your browser plugins or privacy policies are
blocking the hCaptcha service": `render` wraps the widget's constructor in `try … catch` and shows this text for any exception
(`try{var O=new Sr(r,f,m)}catch(Rr){Ne("api",Rr);var A="Your browser plugins …"` in `api.js`), so no error reaches the console.
The DOM trace pins the exception: Chromium goes on from the challenge frame's arrow `svg` (`createElementNS`, five
`setAttribute`) to `svg.style.display = "block"` and the arrow's `path`; the engine leaves the constructor right after the five
`setAttribute` calls. A probe confirms it: in the engine `document.createElementNS("http://www.w3.org/2000/svg", "svg").style` is
`undefined` (Chromium: a `CSSStyleDeclaration`), so `svg.style.display = "block"` throws a `TypeError`. Cause: **missing web
API**, the `style` attribute of SVG elements (CSSOM `ElementCSSInlineStyle` on `SVGElement`). The same probe found more gaps
`api.js` and other widgets touch, not causes here: `svg.createSVGRect` is missing (hCaptcha then picks its PNG images instead
of SVG), and the iframe IDL attributes `frameBorder`, `scrolling` and `allow` are missing (setting them makes plain
properties, `allow` then never reaches the Permissions Policy). Also `document.scripts` is `undefined` (Chromium: an
`HTMLCollection`). Ruled out: user agent, network, frames, all feature probes as for reCAPTCHA. The long script time of the
first run (about 2.4 s in `api.js`) is unchanged but not the cause.

**Google sign-in.** The `rhlk=js` "JavaScript off" page is gone: the engine stays on
`/v3/signin/identifier?flowName=WebLiteSignIn` with the own identity (as Chromium) and on `GlifWebSignIn` with the Firefox mask.
The two identities end differently; two more Google-only runs the same evening (same command, Firefox mask, the tool's console
line with the message's source and line in a local build, not committed) gave the same pictures and errors:

- **Own identity (`WebLiteSignIn`)**: only the links "Forgot email?" and "Learn more about using Guest mode" are painted; the
  logo, the heading, the "Email or phone" field and the buttons are not, although the page's text evidence (`innerText`, which
  counts only rendered text) contains "Sign in Use your Google Account Email or phone …", so they are in the DOM and laid out. In
  the main run the page's script also hit the memory limit, in the two re-runs it did not and the picture was the same, with no
  error at all. So the memory limit is not why the form is missing; the cause is **unknown** (style, layout or paint of the lite
  page; the 3–5 s script and "Other" tasks on the page are the only lead).
- **Firefox mask (`GlifWebSignIn`)**: the **identifier form is drawn completely**
  ([engine-firefox](bot-checks/2026-12-17/google-signin/engine-firefox.png)): logo, "Sign in", "Use your Google Account", the
  "Email or phone" field, "Forgot email?", "Create account" and "Next". Two errors, in all three runs: "The script used more
  memory than allowed and was stopped." (in the identifier page's own inline script) and
  `Uncaught TypeError: Cannot read property 'length' of undefined` at line 677 of Google's sign-in bundle
  (`www.gstatic.com/_/mss/boq-identity/…/k=boq-identity.AccountsSignInUi.en_US…/m=_b,_tp`). The flow takes 17–23 s to the load
  event, 16–17 long tasks (25–30 s), the longest 6.1–9.1 s of style and layout; the text evidence still starts with "Loading".

**The password step is not reached** in this investigation. With the own identity the engine stops before the identifier form is
usable (it is not painted). With the Firefox mask the form is there, but whether it works is open: the memory-limit stop and the
`TypeError` in `AccountsSignInUi` hit the very script that runs the form, so "Next" may have no handler; and the step after
"Next" was not exercised, because the tool types and clicks nothing and the ticket rules out accounts (the identifier step would
need an address). That step is where Google decides whether it accepts the browser ("This browser or app may not be secure"),
so it is also where the user agent and TLS could decide next; it stays **unknown**. Causes: own identity **unknown** (form not
painted); Firefox mask **script limits** (memory) and a **script error** (`length` of `undefined` in `AccountsSignInUi`, most
likely a follow-up of the stopped script); **user agent**: it decides which flow and so whether the form appears.

**Microsoft sign-in.** The `/jsdisabled` jump is gone: the engine stays on the `oauth2/v2.0/authorize` page, but it stays
blank. The page's body is hidden until its script shows it (its inline `$Config` script, which the engine's text evidence
returns because the hidden body has no rendered text), and the script logs
`RangeError: Maximum call stack size exceeded (o->call->…->isStackSizeGreaterThan->getStackSize->r->r->…)` at error level.
Microsoft's `getStackSize` recurses on purpose until the engine throws, to measure the stack; in the engine the code that
follows does not show the page (Chromium: 5 documents, redirects through
office.com and the form). **The password step is not reached**: the engine stops before the identifier form appears. Cause:
**script limits** (call stack depth of the script engine) most likely; whether the RangeError itself or a later step leaves the
body hidden is not visible from the errors.

**GitHub sign-in.** Unchanged from the re-run after #1402: the form is drawn, 7 script errors (`insertRule` not a function,
3 × `indexOf` of undefined, `'i'`/`'n'` not a function, "Unable to get document domain"), 10.8 s to the load event. Not a bot
check; GitHub does not refuse the engine.

### Classified causes (2026-12-17)

| Cause class | Sites | Evidence |
|---|---|---|
| Missing feature: `nonce` IDL attribute (CSP nonce of script-created elements) | Cloudflare challenge | CSP refusal of the orchestration script; `a.nonce = …` in the page; no `nonce` binding, CSP reads only the content attribute |
| Missing web API: `style` of SVG elements | hCaptcha | DOM trace stops after the arrow `svg`'s `setAttribute` calls; probe `svg.style === undefined` |
| Script error in the script engine: BigInt to number | Turnstile | `TypeError: Cannot convert a BigInt value to a number` in the challenge frame |
| Script limits: memory; script error | Google (Firefox mask; own identity in one of three runs) | "The script used more memory than allowed and was stopped." in the identifier page's script; `TypeError: Cannot read property 'length' of undefined` in `AccountsSignInUi` line 677; style and layout tasks of 6–9 s |
| Unknown: form not painted | Google (own identity, `WebLiteSignIn`) | only two links painted, heading, field and buttons in `innerText` but not on screen; same without any error |
| Script limits: call stack depth | Microsoft | `RangeError: Maximum call stack size exceeded` in `getStackSize`; blank page |
| Missing feature: CSSOM `insertRule`; unknown script errors | GitHub | as after #1402 |
| Unknown, narrowed down | reCAPTCHA | `'r3' of undefined` in the anchor frame's protobuf decoding; frame, network, user agent and feature probes ruled out |
| User agent | Google | own identity gets `WebLiteSignIn` (form not painted), Firefox gets `GlifWebSignIn` (form drawn completely); no site refuses either identity |
| TLS fingerprint | none observed | same HTTP status as Chromium everywhere; the Cloudflare challenge stops in the engine before it can tell |
| Solved since the first run | Microsoft, Google, reCAPTCHA, Cloudflare challenge (`<noscript>`, #1400); Turnstile (shadow-tree iframe, #1401) | no `/jsdisabled`, no `rhlk=js`, no fallback frame or text; Turnstile's frame loads and runs |

### Proposed follow-up tickets (prioritised, 2026-12-17)

1. **`nonce` IDL attribute** (P1, Script.Jint bindings and Core's CSP checks): `HTMLElement.nonce`/`SVGElement.nonce` as in HTML
   (the element's internal nonce, set by the IDL attribute and from the content attribute), and the CSP checks of script and style elements read the internal nonce. Where:
   `ManagedWebEngine.Script.Jint` element bindings, `BrowsingContext` (`element.GetAttribute("nonce")` in the script and style
   paths). Expected effect: the Cloudflare managed challenge's orchestration script loads; then whether Cloudflare's checks
   (and TLS fingerprinting) let the engine through becomes visible. Every page with a nonce-based CSP that inserts scripts
   benefits. Small.
2. **`style` on SVG elements** (P1, Script.Jint bindings, Css): `SVGElement.style` as a `CSSStyleDeclaration` of the element's
   inline style, as on HTML elements. Expected effect: `hcaptcha.render` no longer throws; hCaptcha's widget frames get
   created (the next layer then shows). Small.
3. **BigInt to number in the challenge script** (P1, Script.Jint): find the operation in Turnstile's challenge frame that
   throws `Cannot convert a BigInt value to a number` (a diagnostic with the error's stack, or a reduced case from the frame's
   script) and fix it where Jint differs from the spec. Expected effect: Turnstile's widget and the Cloudflare challenge's
   widget can run their check.
4. **Google's lite sign-in form is not painted** (P1, Css/Layout/Paint, a diagnostic first): with the own identity Google
   serves `WebLiteSignIn`, and the engine paints only two links of the identifier form, although heading, field and buttons are
   in `innerText`, without any script error. Find which style, layout or paint step drops them (computed style and fragments
   of the heading and the field). Expected effect: Google's sign-in form comes up without the Firefox mask, the default for
   every host.
5. **Script memory limit, `AccountsSignInUi` error and long tasks on Google's full flow** (P2, Script.Jint limits, Layout): with
   the Firefox mask the form is drawn, but the memory limit stops the identifier page's script and `AccountsSignInUi` throws
   `Cannot read property 'length' of undefined` (line 677); one style and layout task takes 6–9 s. Check whether the limit is too
   low for a real page or memory is held too long, and whether the `TypeError` follows from it. Expected effect: the form's
   script runs completely, so "Next" can work; whether Google then lets the engine on to the password step can only be checked
   with an address (a person's decision about a test account, which this list rules out).
6. **Call stack depth** (P2, Script.Jint limits): Microsoft's `getStackSize` recursion hits the engine's recursion limit; compare
   the engine's depth with a browser's and check why the page stays hidden after the RangeError. Expected effect: Microsoft's identifier form comes up.
7. **Uncaught errors with a stack, and reCAPTCHA's anchor frame** (P2, Core/Script.Jint, diagnostics): the console's uncaught
   errors carry only message, source and line; a stack (function names, columns) would locate errors in minified code. Then
   find why reCAPTCHA's anchor frame decodes `undefined` (`r3` at `recaptcha__en.js:324`). Expected effect: a concrete cause
   for reCAPTCHA, and faster diagnostics for every script error in this list.
8. **Small DOM gaps found by the probes** (P3, Script.Jint bindings): `document.scripts`, `SVGSVGElement.createSVGRect`, and the
   iframe IDL attributes `frameBorder`, `scrolling` and `allow` (`allow` must reach the Permissions Policy of #1425). Expected
   effect: fewer branches into fallbacks in widget scripts; none of them is a blocker in this list.
9. **CSSOM `insertRule` and GitHub's remaining errors** (P3, Css/Script.Jint): unchanged from the first run's GitHub notes.
   Expected effect: GitHub's sign-in scripts run without errors.
10. **Re-run after 1 to 6** (P3, tests): the same list and diagnostics; then Cloudflare's verdict on the engine, the TLS
   question, and whether Google's form works with both identities.

## First run of 2026-12-16 (#1389, before)

### How it was measured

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

### Overview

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

### Per site

Paths are below [bot-checks/](bot-checks/). Script and tasks: the engine's cumulative script time and engine-thread task time
in ms; long tasks: count (sum).

#### Cloudflare Turnstile demo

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

#### Cloudflare managed challenge (scrapingcourse.com)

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

#### reCAPTCHA v2 demo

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

#### hCaptcha demo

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

#### Google sign-in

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

#### Microsoft sign-in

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

#### GitHub sign-in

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

### Classified causes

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

### Proposed follow-up tickets (prioritised)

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
