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
failed=0
while IFS= read -r page; do
  out="${page%.html}.png"
  if timeout 120 dotnet "$headless" render "$page" --out "$out" --width 1024 --height 768 --full-page > /dev/null; then
    echo "$out"
  else
    echo "Failed to render $page" >&2
    failed=1
  fi
done < <(find tests/reference-pages -mindepth 2 -maxdepth 2 -name '*.html' | sort)
exit "$failed"
