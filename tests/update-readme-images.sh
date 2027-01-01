#!/usr/bin/env bash
# Regenerates every image README.md shows, into docs/images/, and prints each file it writes:
# - the gallery: the reference pages in the list below, rendered by the headless host in Release;
# - the hero image: the demo window with the F12 inspector, taken by the demo's own screenshot test;
# - the Blazor image: the template app's Counter page, taken by the Blazor end-to-end test;
# - the printing images: the first two printed pages of print/article, taken by the Core print test (#1301).
# - the Acid2 image: the engine's rendering of tests/data/acid/acid2/test.html#top, taken by the WPT runner's Acid2 step
#   from its local server (#1332).
# Run it when a ticket changes what a person sees, then check the changed images and commit them (CLAUDE.md, "README").
# Needs no network, no Docker and no secrets. Exits non-zero when an image fails to render.
# Usage: tests/update-readme-images.sh
set -euo pipefail

cd "$(dirname "$0")/.."
dotnet build src/Hosts/ManagedWebEngine.Host.Headless -c Release -v quiet

headless="src/Hosts/ManagedWebEngine.Host.Headless/bin/Release/net11.0/ManagedWebEngine.Host.Headless.dll"
# WebGPU: the same adapter as the autotest run (a driver of the machine, or Playwright's SwiftShader).
# shellcheck source=tests/webgpu-probe.sh
source tests/webgpu-probe.sh
echo "WebGPU adapter: ${webgpu_adapter:-none}"

# The gallery: reference page (below tests/reference-pages), image name (in docs/images), render options.
# Keep in step with the gallery in README.md.
gallery=(
  "backgrounds/gradient-hero.html|gradients.png|--width 1024 --height 100 --scale 2 --full-page"
  "shadows/cards-button-heading.html|shadows.png|--width 1024 --height 100 --scale 2 --full-page"
  "svg-images/svg-images.html|svg-images.png|--width 1024 --height 100 --scale 2 --full-page"
  "svg-images/inline-svg.html|inline-svg.png|--width 1024 --height 100 --scale 2 --full-page"
  "transforms/transforms.html|transforms.png|--width 1024 --height 100 --scale 2 --full-page"
  "bidi/mixed.html|bidi.png|--width 680 --height 100 --scale 2 --full-page"
  "grid/spanning-items.html|grid.png|--width 1024 --height 100 --scale 2 --full-page"
  "canvas/chart.html|canvas.png|--width 1024 --height 100 --scale 2 --full-page"
  "webgpu/cube.html|webgpu.png|--width 1024 --height 100 --scale 2 --full-page"
  "effects/clip-and-mask.html|clip-and-mask.png|--width 1024 --height 100 --scale 2 --full-page"
  "transforms/3d.html|transforms-3d.png|--width 1024 --height 100 --scale 2 --full-page"
  "multicol/article.html|multicol.png|--width 1024 --height 100 --scale 2 --full-page"
  "block-inline/line-clamp-cards.html|line-clamp.png|--width 1024 --height 100 --scale 2 --full-page"
  "writing-modes/sidebar-label.html|writing-modes.png|--width 680 --height 100 --scale 2 --full-page"
  "backgrounds/canvas-image.html|canvas-background.png|--width 1024 --height 100 --scale 2 --full-page"
)

failed=0
for entry in "${gallery[@]}"; do
  IFS='|' read -r page image options <<< "$entry"
  if [[ "$page" == webgpu/* ]] && [ -z "$webgpu_adapter" ]; then
    echo "No WebGPU adapter on this machine: docs/images/$image left as it is." >&2
    continue
  fi
  # shellcheck disable=SC2086 # the options are split into arguments on purpose
  if timeout 120 dotnet "$headless" render "tests/reference-pages/$page" --out "docs/images/$image" $options > /dev/null; then
    echo "docs/images/$image"
  else
    echo "Failed to render tests/reference-pages/$page" >&2
    failed=1
  fi
done

# The hero image: the demo window with the inspector docked, from its screenshot test on Avalonia's headless platform.
screenshots=$(mktemp -d)
trap 'rm -rf "$screenshots"' EXIT
if MANAGEDWEBENGINE_SCREENSHOTS="$screenshots" dotnet test --project tests/ManagedWebEngine.Host.Demo.Tests -c Release \
    --no-ansi --no-progress \
    --filter-method "*.F12_docks_the_inspector_with_the_selected_heading_highlighted_and_its_styles" > "$screenshots/test.log" 2>&1 \
  && [ -f "$screenshots/demo/inspector.png" ]; then
  cp "$screenshots/demo/inspector.png" docs/images/demo-inspector.png
  echo "docs/images/demo-inspector.png"
else
  cat "$screenshots/test.log" >&2
  echo "Failed to take the demo window screenshot (demo/inspector.png)" >&2
  failed=1
fi
# The Blazor gallery image: the template app's Counter page after three clicks, from the Blazor end-to-end test (#1258).
if MANAGEDWEBENGINE_SCREENSHOTS="$screenshots" dotnet test --project tests/ManagedWebEngine.Host.Headless.Tests -c Release \
    --no-ansi --no-progress \
    --filter-class "ManagedWebEngine.Host.Headless.Tests.BlazorTests" > "$screenshots/blazor.log" 2>&1 \
  && [ -f "$screenshots/blazor/counter.png" ]; then
  cp "$screenshots/blazor/counter.png" docs/images/blazor-counter.png
  echo "docs/images/blazor-counter.png"
else
  cat "$screenshots/blazor.log" >&2
  echo "Failed to take the Blazor screenshot (blazor/counter.png)" >&2
  failed=1
fi
# The printing gallery images (#1301): the first two pages of print/article as printed, painted from the paginated display
# lists by the Core print test; the first page of print/margin-boxes and print/article with headers and footers (#1455).
if MANAGEDWEBENGINE_SCREENSHOTS="$screenshots" dotnet test --project tests/ManagedWebEngine.Core.Tests -c Release \
    --no-ansi --no-progress \
    --filter-class "ManagedWebEngine.Core.Tests.PrintTests" > "$screenshots/print.log" 2>&1 \
  && [ -f "$screenshots/print/page-1.png" ] && [ -f "$screenshots/print/page-2.png" ] \
  && [ -f "$screenshots/print/margin-boxes-page-1.png" ] && [ -f "$screenshots/print/headers-and-footers-page-1.png" ]; then
  cp "$screenshots/print/page-1.png" docs/images/print-page-1.png
  cp "$screenshots/print/page-2.png" docs/images/print-page-2.png
  cp "$screenshots/print/margin-boxes-page-1.png" docs/images/print-margin-boxes.png
  cp "$screenshots/print/headers-and-footers-page-1.png" docs/images/print-headers-and-footers.png
  echo "docs/images/print-page-1.png"
  echo "docs/images/print-page-2.png"
  echo "docs/images/print-margin-boxes.png"
  echo "docs/images/print-headers-and-footers.png"
else
  cat "$screenshots/print.log" >&2
  echo "Failed to take the printed pages (print/page-1.png, print/page-2.png, print/margin-boxes-page-1.png, print/headers-and-footers-page-1.png)" >&2
  failed=1
fi
# The Acid2 image (#1332): the engine's current rendering of test.html#top, from the WPT runner's Acid2 step, which serves the
# vendored folder from its local server (the test's /404/ object needs it), so no network.
if dotnet build tests/ManagedWebEngine.Conformance.Wpt -c Release -v quiet > "$screenshots/acid2-build.log" 2>&1 \
  && dotnet run --project tests/ManagedWebEngine.Conformance.Wpt -c Release --no-build -- \
    --acid2 tests/data/acid/acid2 "$screenshots/acid2" "$screenshots/acid" > "$screenshots/acid2.log" 2>&1 \
  && [ -f "$screenshots/acid/acid2-test.png" ]; then
  cp "$screenshots/acid/acid2-test.png" docs/images/acid2.png
  echo "docs/images/acid2.png"
else
  cat "$screenshots/acid2-build.log" "$screenshots/acid2.log" >&2 2> /dev/null || true
  echo "Failed to render Acid2 (acid/acid2-test.png)" >&2
  failed=1
fi
exit "$failed"
