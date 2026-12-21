#!/usr/bin/env bash
# Re-renders every reference page and overwrites its committed reference image
# tests/reference-pages/<feature>/<page>.png, exactly as the render step of tests/run-autotest.sh renders it
# (headless host in Release, 1024x768, full page). Run it when a ticket changes rendering on purpose, then check the
# changed images and commit them.
# Usage: tests/update-references.sh
set -euo pipefail

cd "$(dirname "$0")/.."
dotnet build src/Hosts/ManagedWebEngine.Host.Headless -c Release -v quiet

# Keep in step with the render step of tests/run-autotest.sh.
headless="src/Hosts/ManagedWebEngine.Host.Headless/bin/Release/net11.0/ManagedWebEngine.Host.Headless.dll"
# WebGPU (#1219): the same adapter as the autotest run (a driver of the machine, or Playwright's SwiftShader). Without one,
# a page with a <page>.no-adapter.png reference gets that one updated instead of <page>.png.
# shellcheck source=tests/webgpu-probe.sh
source tests/webgpu-probe.sh
echo "WebGPU adapter: ${webgpu_adapter:-none}"
failed=0
while IFS= read -r page; do
  out="${page%.html}.png"
  if [ -n "${MANAGEDWEBENGINE_REFERENCE_VARIANT:-}" ] && [ -f "${page%.html}.$MANAGEDWEBENGINE_REFERENCE_VARIANT.png" ]; then
    out="${page%.html}.$MANAGEDWEBENGINE_REFERENCE_VARIANT.png"
  fi
  if timeout 120 dotnet "$headless" render "$page" --out "$out" --width 1024 --height 768 --full-page > /dev/null; then
    echo "$out"
  else
    echo "Failed to render $page" >&2
    failed=1
  fi
done < <(find tests/reference-pages -mindepth 2 -maxdepth 2 -name '*.html' | sort)
# The printed pages of tests/reference-pages/print/article.html (#1301) and margin-boxes.html (#1455): their .print-page-N.png, written by the
# Core test that renders them from the paginated display lists.
if MANAGEDWEBENGINE_UPDATE_REFERENCES=1 dotnet test --project tests/ManagedWebEngine.Core.Tests -c Release -v quiet -- --filter-class "*.PrintTests" > /dev/null; then
  echo "tests/reference-pages/print/article.print-page-1.png"
  echo "tests/reference-pages/print/article.print-page-2.png"
  echo "tests/reference-pages/print/margin-boxes.print-page-1.png"
  echo "tests/reference-pages/print/margin-boxes.print-page-2.png"
else
  echo "Failed to render the printed pages" >&2
  failed=1
fi
exit "$failed"
