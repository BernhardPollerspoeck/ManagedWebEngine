# Mail corpus (#1491)

HTML mails (`.eml`) for the mail corpus check of the real-site program (acceptance criterion D of release 1). Each mail is
taken apart (HTML part, `cid:` parts), shown from the string in a page in mail mode, once before and once after the host
releases remote content, and compared with Chromium (the same HTML):

```sh
dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- tests/data/mail-corpus <results-folder> --mail-corpus
```

The program writes `report.md` (verdict per mail, both states of both browsers side by side) and `results.json` into the
results folder; its exit code is 1 when a mail fails. Not part of the autotest run and not in CI.

## Source and licence

Every mail here is **self-made** for #1491 (no real mail, no personal data): the brands, people, addresses, account
numbers and hosts are made up; the hosts end in `.example` (RFC 2606), so no request ever leaves the machine. The
notifications imitate the layout of large services' mails under made-up names. Licence: MIT, as the repository
(`LICENSE`). The anonymised real mails the CEO supplies later go here too, each with its source in the
table below.

Remote content is answered by the check's local server (the page's HTTP proxy), not by these hosts: an image is a PNG of
one colour, as large as a `WIDTHxHEIGHT` in its path says (else 1×1, a tracking pixel), a style sheet shows the elements of
class `remote-banner`, everything else is 404. The mails use `http:` for their remote content; `https:` would be counted
(CONNECT) and refused.

| Mail | Kind | What it tests | Source |
|---|---|---|---|
| `newsletter-01-lindenhof` … `newsletter-07-tonstudio` | Newsletter | 600 px table layout, logo, hero, two-column offers, `background` attribute (odd ones), tracking pixel; HTML part in base64 or quoted-printable | self-made, MIT |
| `invoice-01` … `invoice-05` | Invoice | table of positions with `border-collapse`; 01, 03, 05 with a remote logo, 02 and 04 without any remote content; 04 in windows-1252 | self-made, MIT |
| `notification-01-signin` … `notification-07-social` | Notification in the style of large services | card layout with button, brand image, avatar (odd ones), tracking pixel; 01, 04, 07 with a remote style sheet (`<link>`) | self-made, MIT |
| `cid-01-signature` … `cid-05-mixed` | `cid:` images | multipart/related with two to four embedded PNGs as `<img src="cid:">` and one as CSS background; 03 and 05 also with a remote banner | self-made, MIT |
| `style-01-responsive` … `style-04-import` | `<style>` in the head | media query, classes, a dark theme with `!important`, `@import` of a remote style sheet | self-made, MIT |
| `wide-01` … `wide-04` | Very wide | tables of 1000 to 1800 px in an 800 px viewport: image tiles, a 14- and a 20-column table | self-made, MIT |

## First run (2026-12-25, #1491)

32 mails, Chromium 1248 (Playwright), in-process engine with system fonts, 800×1000: **23 passed, 9 failed**. Before the
release the server counted **0 requests** for every mail; every origin it saw after the release had been reported as
blocked; every blocked origin sent requests after the release. All 9 failures are differences to Chromium, the
follow-up points (rendering fixes are not part of #1491):

1. **`align="center"` on a table cell does not centre a nested table** (newsletter-01 … 07, cid-03): the 600 px table sits
   at the left edge, and the cell's centring is inherited as `text-align: center` into the nested table's cells, where
   Chromium starts them left. Similarity after the release about 80 %, blocked about 86 %.
2. **The `background` attribute of a table cell draws no image** (newsletter-01, 03, 05, 07): Chromium tiles the image
   under the cell, the engine shows only its `background-color`.
3. **The body's background does not fill the canvas** (style-03-dark, also below the newsletters): the engine paints the
   body's background only behind the body's box and leaves the rest of the viewport white; Chromium propagates it to the
   canvas (CSS Backgrounds 3, section 2.11.2) and fills the whole viewport. style-03-dark (a short dark mail) is therefore
   only about 27 % alike in both states.
4. **https is not served by the check's server** (the runner, not the engine): it counts a CONNECT and refuses it, so the
   corpus mails use `http:`. The anonymised real mails the CEO supplies will load nearly all remote content over https;
   for them the server needs to answer https too (a test certificate the engine trusts), otherwise their released state
   shows no remote content, although the rule "every blocked origin sent a request" holds through the refused CONNECT.
