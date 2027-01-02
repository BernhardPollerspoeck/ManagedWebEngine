# Paint tasks over 1 s: timelane, proxypass, nodus (#1651)

In the closing measurement of #1624 (`docs/investigations/layout-baseline.md` on its branch, "Why the targets are missed")
timelane (1.26 s), proxypass (1.12 s) and nodus (1.0 s) had a long task of kind `Paint`. This note names what made those tasks
and what changed. Measured with Script.IL, as #1624's table of causes; the SVG decoder is the same for both script engines.

## What a `Paint` task counts

`PagePerformance.AddFrame` adds the paint and the raster time of a frame to the task (`RenderingPipeline.PaintFrame`):

- **paint**: the paint phase, `PaintPhase.BuildDisplayList` (fragments to display list);
- **raster**: the vector images (`ImageCache.RasterizeVectorImages`: SVG images and inline SVG rasterised at their drawn
  size), the compositor with the Skia backend (`LayerCompositor.Composite`, `SkiaPaintBackend.Render`) and the read-back of
  the pixels (`IRenderSurface.ReadPixels`).

## Measured

Measured on 2027-01-02 on `main` at `cc2962e30`, agent container with 2 cores, Release, Script.IL; the three lines of
`tests/real-sites.txt` in a list of their own:

```
grep -E '^(timelane|proxypass|nodus)' tests/real-sites.txt > artifacts/three.txt
dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- artifacts/three.txt artifacts/paint-1 --layout-metrics --engine il
```

For the split, a temporary build (not committed) wrote to stderr for every frame over 150 ms the time of each of the steps
above, the display list's item counts per type, the Skia backend's time per item type, and Svg.Skia's parse and picture time
of every SVG. What it showed, in each of two runs:

| Page | Paint task | Paint phase | Vector images | Compositor (Skia) | Read-back | Display list |
|---|---:|---:|---:|---:|---:|---|
| timelane | 956–995 ms | 4–5 ms | 898–932 ms | 50–55 ms | 3–4 ms | 862 items: 447 `DrawGlyphs`, 125 `DrawBorder`, 109 `FillRoundedRect`, 63 clips, 7 box shadows, 4 images |
| proxypass | 1009–1091 ms | 5–6 ms | 952–1030 ms | 48–51 ms | 3–4 ms | 25 compositor layers, 651 items in them, 74 drawn |
| nodus | 981–1002 ms | 2–3 ms | 956–974 ms | 21–22 ms | 3 ms | 238 items: 101 `DrawGlyphs`, 33 `FillRoundedRect`, 20 clips, 17 box shadows |

- **One raster step makes the task:** the vector images, and of them a single SVG: the "VerifiedApp" badge all three pages
  embed (`<img src="https://verifiedapp.io/b/….svg">`, 250×40, drawn at 220×36, 350×56 and 250×40). Svg.Skia took 873 ms
  (timelane), 996 ms (proxypass) and 962 ms (nodus) to build its picture (`SKSvg.FromSvgDocument`); drawing it into the
  bitmap took 2 to 3 ms. The other SVGs of the pages (icons of 20 to 62 px, a favicon) took 0 to 150 ms, the first of each
  page the most.
- The paint phase, the display items and the compositor are not the cause: 2 to 6 ms of paint phase, 21 to 55 ms of
  compositor. The slowest items of the Skia backend are the pages' photos (`DrawImage`, proxypass 112 to 125 ms for three
  on its full-page screenshot); `DrawBackdrop`, `DrawGradient`, `DrawBoxShadow` and `DrawGlyphs` stay under 10 ms each.
- **Why the badge is slow:** its `<text>` and `<tspan>` name font stacks the system lacks
  (`-apple-system,BlinkMacSystemFont,Segoe UI,Helvetica,Arial,sans-serif` in three weights and
  `ui-monospace,SFMono-Regular,Consolas,monospace`). In a small program of its own on the same machine, with SkiaSharp's
  fontconfig build as in the engine (Text.HarfBuzz brings it), the badge took 0.85 to 1.2 s the first time and 10 to 17 ms
  the second; of the first time only about 120 ms were JIT (`JitInfo`) and 0.7 MB were allocated, the rest was native.
  Without any `font-family` the same text took 19 ms, with `font-family="Arial"` 99 ms, with the stack above 253 ms, per
  text run. Svg.Skia's two typeface providers (`FontManagerTypefaceProvider`, `DefaultTypefaceProvider`) answer such a
  stack with no typeface at all, 25 to 40 ms a call and without a cache, and Svg.Skia's own fallback after that is
  slower still; with a provider that always answers, the badge took 252 instead of 847 ms, the rest being the first use
  of Svg.Skia in the process (its parser's tables, the JIT of its drawing and text code).

## What changed

`SvgImageDecoder` (`src/Rendering/ManagedWebEngine.Images.Svg`):

- **Font-family lists:** Svg.Skia gets one typeface provider of the decoder's own instead of its two: it takes the first
  family of the list the system's font manager has (`SKFontManager.MatchFamily`; generic families such as `sans-serif`
  and `monospace` through the system's aliases), else the default typeface in the same weight, width and slant, and it
  never answers with nothing. Its answer is kept per list and style for the whole process. On this machine the stack
  above now gives Liberation Sans (for `Arial`, as Chromium on Linux does) where Svg.Skia took the fallback before.
- **Warm-up:** the first decoder of a process starts a thread pool task that parses and rasterises a tiny SVG (a rounded
  rect, a nested viewport with a stroked path, an animated polyline, text with letter spacing and tspans). It runs
  while the page loads, so the paint task no longer pays for Svg.Skia's first use. Every `Decode` waits for the warm-up
  to end first, so Svg.Skia is never used from two threads at once; an image exists only after a decode, so its rasters
  come after the warm-up too.

In the small program the badge after both changes took 140 to 160 ms the first time (before 0.85 to 1.2 s) and 10 to
12 ms after that. The warm-up alone (the first commit of this ticket, measured in one run of the three pages) left the
badge at 0.86 to 0.97 s in the engine: the font stacks were the larger part.

## After

Three runs of the three pages as above, one after the other, on the ticket branch with both changes (the longest task
of kind `Paint` of each page's lifetime, `evidence.longestTasks` in `results.json`; before: the two measuring runs on
`main`), Script.IL:

| Page | Paint task before (2 runs) | Paint task after, runs 1 / 2 / 3 | Longest frame after | Vector images in it | Longest task after (any kind) |
|---|---:|---:|---:|---:|---:|
| timelane | 1015, 976 ms | under 175 / 277 / under 252 ms | 221 / 281 / 263 ms | 149 / 176 / 181 ms | 2172 / 2886 / 2483 ms |
| proxypass | 1115, 1219 ms | under 360 / 379 / 591 ms | 407 / 264 / 285 ms | 168 / 183 / 197 ms | 2384 / 2179 / 2342 ms |
| nodus | 1029, 1062 ms | under 282 / 254 / 308 ms | 217 / 191 / 228 ms | 191 / 165 / 199 ms | 1873 / 1839 / 2116 ms |

- "Under x": no task of kind `Paint` among the page's five longest tasks (the runner keeps five), so the paint task is
  shorter than the fifth longest, x.
- The longest frame and the vector images in it come from the same temporary measuring build as above (frames over
  150 ms); the badge's frame is 0.2 to 0.3 s now, of which the vector images are 150 to 200 ms, the paint phase 5 to 7 ms
  and the compositor about 50 ms. The slowest frame left is a later one of proxypass's full page with its photos
  (compositor 323 ms, read-back 79 ms), no vector image in it.
- **Target reached:** no paint task over 1 s on the three pages, in all three runs. The pages' longest tasks are still
  their first ones of 1.8 to 2.9 s (`Other` and `StyleLayout`), which this ticket does not touch.
- Load: the three runs ran with the host at a load average of 4 to 8 on its 2 cores (other containers). Two runs of the
  same build before them, while a build of ours ran beside them or the host was still busier, gave document first tasks
  of 3.3 to 7.5 s, twice the usual, and paint tasks of 0.6 to 2.0 s (proxypass once 1967 ms); they are not in the table,
  as the runs of #1624 repeated disturbed runs too.

Run again (the measuring build is not needed for the paint task itself, only for the split per frame):

```
grep -E '^(timelane|proxypass|nodus)' tests/real-sites.txt > artifacts/three.txt
dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- artifacts/three.txt artifacts/paint-1 --layout-metrics --engine il
# the same with -2 and -3; the paint tasks are in results.json under evidence.longestTasks
```
