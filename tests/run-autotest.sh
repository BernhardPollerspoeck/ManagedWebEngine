#!/usr/bin/env bash
# Builds the solution, runs every test project and writes a Markdown summary.
# Usage: tests/run-autotest.sh [--test262] [--wpt-testharness-all] [--speedometer] [results-folder]   (default: artifacts/autotest)
#   --test262              also runs the test262 suite against the script engine (long; the nightly workflow uses it).
#   --wpt-testharness-all  runs every vendored WPT testharness.js page instead of the dom/events subset (long; nightly).
#   --speedometer          also runs Speedometer 3 in the engine and in Playwright's Chromium (long; nightly).
# Exit code 0 means every test passed; any failing test, a failed build or a rendered reference page that differs from
# its committed reference image makes it non-zero.
set -uo pipefail

cd "$(dirname "$0")/.."
run_test262=0
testharness_all=0
run_speedometer=0
while [ $# -gt 0 ]; do
  case "$1" in
    --test262) run_test262=1; shift ;;
    --wpt-testharness-all) testharness_all=1; shift ;;
    --speedometer) run_speedometer=1; shift ;;
    *) break ;;
  esac
done
results="${1:-artifacts/autotest}"
rm -rf "$results"
mkdir -p "$results/trx" "$results/screenshots"
# Tests that render write their PNGs below this folder (<results>/screenshots/<feature>/<case>.png).
export MANAGEDWEBENGINE_SCREENSHOTS="$(cd "$results/screenshots" && pwd)"

# The renderer's Windows sandbox (AppContainer, job object) and the Media Foundation media backend are tested in the
# Windows CI job only: left out here by name.
# The GStreamer media backend's contract tests (#1203) need the system's GStreamer with every element they use: the backend's
# (playbin, appsrc, appsink; libgstapp-1.0 is loaded by appsrc and appsink), the clip's (videotestsrc, jpegenc, avimux,
# avidemux, jpegdec) and the fragmented segments' of the segment mode (#1205: qtmux, qtdemux). Asked with gst-inspect-1.0 (gstreamer1.0-tools); where it or an element is missing, the class is left
# out by name and report.md says what was missing. The unit tests of its bus mapping and installation pages run anyway.
left_out=(--filter-not-class "ManagedWebEngine.Host.Headless.Tests.WindowsSandboxTests"
  --filter-not-class "ManagedWebEngine.Contracts.Tests.Media.MediaFoundationBackendContractTests")
gstreamer_missing=""
if ! command -v gst-inspect-1.0 > /dev/null 2>&1; then
  gstreamer_missing="gst-inspect-1.0 is not installed, so GStreamer and its elements cannot be checked (in the agent container GStreamer is not installed at all: no \`libgstreamer-1.0.so.0\`, and there is no root to install it)"
else
  for element in playbin appsrc appsink videotestsrc jpegenc avimux avidemux jpegdec qtmux qtdemux; do
    if ! gst-inspect-1.0 --exists "$element" > /dev/null 2>&1; then
      gstreamer_missing="${gstreamer_missing:+$gstreamer_missing, }\`$element\`"
    fi
  done
  if [ -n "$gstreamer_missing" ]; then gstreamer_missing="these GStreamer elements are missing: $gstreamer_missing"; fi
fi
if [ -n "$gstreamer_missing" ]; then
  left_out+=(--filter-not-class "ManagedWebEngine.Contracts.Tests.Media.GStreamerMediaBackendContractTests")
fi
# The GPU contract tests (#1219) need a WebGPU adapter. tests/webgpu-probe.sh asks the engine (built first for that)
# whether wgpu finds one, with a driver of the machine or with Playwright's SwiftShader; without one they are left out by
# name, and report.md says why.
headless="src/Hosts/ManagedWebEngine.Host.Headless/bin/Release/net11.0/ManagedWebEngine.Host.Headless.dll"
dotnet build src/Hosts/ManagedWebEngine.Host.Headless -c Release -v quiet > "$results/webgpu-probe-build.log" 2>&1 || true
webgpu_adapter=""
webgpu_driver=""
if [ -f "$headless" ]; then
  # shellcheck source=tests/webgpu-probe.sh
  source tests/webgpu-probe.sh
fi
if [ -z "$webgpu_adapter" ]; then
  export MANAGEDWEBENGINE_REFERENCE_VARIANT=no-adapter
  left_out+=(--filter-not-class "ManagedWebEngine.Contracts.Tests.Gpu.WgpuGpuContract")
  left_out+=(--filter-not-class "ManagedWebEngine.Contracts.Tests.Gpu.IpcWgpuGpuContract")
fi
dotnet test --solution ManagedWebEngine.slnx -c Release --no-ansi --no-progress \
  --results-directory "$results/trx" --report-xunit-trx \
  "${left_out[@]}" 2>&1 | tee "$results/dotnet-test.log"
status=${PIPESTATUS[0]}

# The html5lib tree-construction suite: its numbers go into report.md, its failures never change the exit code.
dotnet run --project tests/ManagedWebEngine.Conformance.Html5Lib -c Release -- \
  tests/data/html5lib-tests/tree-construction "$results/html5lib" tests/ManagedWebEngine.Conformance.Html5Lib/baseline.txt \
  2>&1 | tee "$results/html5lib.log"
html5lib_status=${PIPESTATUS[0]}

# The WPT reftests (with and without scripts): rendered by the headless host, numbers into report.md, never the exit code.
dotnet run --project tests/ManagedWebEngine.Conformance.Wpt -c Release -- \
  tests/data/wpt "$results/wpt" tests/ManagedWebEngine.Conformance.Wpt/baseline.txt \
  2>&1 | tee "$results/wpt.log"
wpt_status=${PIPESTATUS[0]}

# The WPT testharness.js pages: run in the headless engine, their results read from the console, passed subtests out of
# all subtests into report.md, never the exit code. The default run takes dom/events/ (a few minutes on two cores) with
# its baseline; --wpt-testharness-all (nightly) runs every vendored testharness.js page against the baseline of all.
if [ "$testharness_all" -eq 1 ]; then
  testharness_args=(tests/ManagedWebEngine.Conformance.Wpt/baseline-testharness-all.txt)
else
  testharness_args=(tests/ManagedWebEngine.Conformance.Wpt/baseline-testharness.txt dom/events/)
fi
dotnet run --project tests/ManagedWebEngine.Conformance.Wpt -c Release -- \
  --testharness tests/data/wpt "$results/wpt-testharness" "${testharness_args[@]}" \
  2>&1 | tee "$results/wpt-testharness.log"
testharness_status=${PIPESTATUS[0]}

# test262 against IScriptEngine (Jint), only with --test262: numbers into report.md, never the exit code.
test262_status=0
if [ "$run_test262" -eq 1 ]; then
  dotnet run --project tests/ManagedWebEngine.Conformance.Test262 -c Release -- \
    tests/data/test262 "$results/test262" tests/ManagedWebEngine.Conformance.Test262/baseline.txt \
    2>&1 | tee "$results/test262.log"
  test262_status=${PIPESTATUS[0]}
fi

# Speedometer 3 (tests/data/speedometer), only with --speedometer: each default workload in a fresh page of the engine and
# of Playwright's Chromium (when installed), from a local server; scores and per-workload results into report.md, never
# the exit code.
speedometer_status=0
if [ "$run_speedometer" -eq 1 ]; then
  dotnet run --project tests/ManagedWebEngine.Benchmarks.Speedometer -c Release -- \
    tests/data/speedometer "$results/speedometer" \
    2>&1 | tee "$results/speedometer.log"
  speedometer_status=${PIPESTATUS[0]}
fi

# Acid2: test.html#top and reference.html of tests/data/acid/acid2 from the WPT runner's local server, compared pixel by
# pixel; both PNGs go to <results>/screenshots/acid/, the line "Acid2: passed" or "failed (N differing pixels)" into
# report.md, never the exit code.
dotnet run --project tests/ManagedWebEngine.Conformance.Wpt -c Release -- \
  --acid2 tests/data/acid/acid2 "$results/acid2" "$results/screenshots/acid" \
  2>&1 | tee "$results/acid2.log"
acid2_status=${PIPESTATUS[0]}

# Render step: every tests/reference-pages/<feature>/<page>.html through the headless host to
# <results>/screenshots/<feature>/<page>.png (1024x768, full page). A page that fails to render is listed in report.md
# but does not change the exit code.
# With --timings the host prints one line of phase timings per page; they go into the "Render timings" table.
headless="src/Hosts/ManagedWebEngine.Host.Headless/bin/Release/net11.0/ManagedWebEngine.Host.Headless.dll"
rendered=()
render_failed=()
render_timings=()
render_ran=0
if [ -f "$headless" ]; then
  render_ran=1
  : > "$results/render.log"
  while IFS= read -r page; do
    feature=$(basename "$(dirname "$page")")
    name=$(basename "$page" .html)
    mkdir -p "$results/screenshots/$feature"
    # The animations pages (1 s animations) are shown at fixed times: 0 ms, 500 ms (50 %) and 1000 ms (end), as
    # <page>-0.png, <page>-50.png and <page>-end.png (--animation-time, #1184); every other page once, as <page>.png.
    if [ "$feature" = "animations" ]; then
      shots=("$name-0:0" "$name-50:500" "$name-end:1000")
    else
      shots=("$name:")
    fi
    for shot in "${shots[@]}"; do
      shot_name=${shot%%:*}
      time=${shot#*:}
      out="$results/screenshots/$feature/$shot_name.png"
      extra=()
      if [ -n "$time" ]; then extra=(--animation-time "$time"); fi
      if message=$(timeout 120 dotnet "$headless" render "$page" --out "$out" --width 1024 --height 768 --full-page --timings "${extra[@]}" 2>&1); then
        rendered+=("$feature/$shot_name")
        # "timings parse=1.2 style=3.4 layout=5.6 paint=0.7 raster=2.1 total=40.3" -> "| page | 1.2 | 3.4 | 5.6 | 0.7 | 2.1 | 40.3 |"
        timings=$(echo "$message" | grep -m1 '^timings ' | sed -E 's/^timings parse=([^ ]*) style=([^ ]*) layout=([^ ]*) paint=([^ ]*) raster=([^ ]*) total=([^ ]*)$/| \1 | \2 | \3 | \4 | \5 | \6 |/')
        if [ -n "$timings" ]; then render_timings+=("| $feature/$shot_name $timings"); fi
      else
        render_failed+=("$feature/$shot_name: $(echo "$message" | head -1)")
      fi
      echo "$message" >> "$results/render.log"
    done
  done < <(find tests/reference-pages -mindepth 2 -maxdepth 2 -name '*.html' | sort)
fi

# Render comparison: every rendered page against its committed reference tests/reference-pages/<feature>/<page>.png.
# A changed page makes the run fail (a changed rendering must be accepted on purpose with tests/update-references.sh);
# a page without a reference is reported as new and does not. Diff images go to <results>/screenshots/diff/.
compare_status=0
if [ "$render_ran" -eq 1 ]; then
  dotnet run --project tests/ManagedWebEngine.RenderCompare -c Release -- \
    tests/reference-pages "$results/screenshots" "$results/screenshots/diff" "$results/render-compare" \
    2>&1 | tee "$results/render-compare.log"
  compare_status=${PIPESTATUS[0]}
  if [ "$status" -eq 0 ] && [ "$compare_status" -ne 0 ]; then status=$compare_status; fi
fi

# Conformance history: the passed share of every suite over time, from the git history of tests/*/baseline.txt, to
# <results>/conformance-history.csv and <results>/conformance-history/<suite>.svg. Without history (a shallow clone) it
# says so in report.md; it never changes the exit code.
dotnet run --project tests/ManagedWebEngine.Conformance.History -c Release -- . "$results" \
  2>&1 | tee "$results/conformance-history.log"
history_status=${PIPESTATUS[0]}

report="$results/report.md"
{
  echo "# Automated tests"
  echo
  if [ "$status" -eq 0 ]; then echo "Result: **passed**"; else echo "Result: **failed** (exit code $status)"; fi
  if [ "$compare_status" -eq 1 ]; then
    echo
    echo "The render comparison found changed pages (see \"Render comparison\")."
  elif [ "$compare_status" -ne 0 ]; then
    echo
    echo "The render comparison did not run (exit code $compare_status). See \`render-compare.log\`."
  fi
  echo
  echo "| Suite | Passed | Failed | Skipped |"
  echo "|---|---:|---:|---:|"
  shopt -s nullglob
  trx_files=("$results"/trx/*.trx)
  for trx in "${trx_files[@]}"; do
    suite=$(grep -o 'storage="[^"]*"' "$trx" | head -1 | sed -E 's/storage="(.*)"/\1/; s#.*[/\\]##; s/\.dll$//')
    passed=$(grep -o '<UnitTestResult [^>]*outcome="Passed"' "$trx" | wc -l)
    failed=$(grep -o '<UnitTestResult [^>]*outcome="Failed"' "$trx" | wc -l)
    skipped=$(grep -o '<UnitTestResult [^>]*outcome="NotExecuted"' "$trx" | wc -l)
    echo "| ${suite:-unknown} | $passed | $failed | $skipped |"
  done | sort
  echo
  failed_names=$(for trx in "${trx_files[@]}"; do
    grep -o '<UnitTestResult [^>]*outcome="Failed"[^>]*>' "$trx" | sed -E 's/.*testName="([^"]*)".*/- `\1`/'
  done)
  if [ -n "$failed_names" ]; then
    echo "## Failed tests"
    echo
    echo "$failed_names" | sed 's/&quot;/"/g; s/&amp;/\&/g; s/&lt;/</g; s/&gt;/>/g'
    echo
  fi
  if [ ${#trx_files[@]} -eq 0 ]; then
    echo "No test results: the build or the test run failed before any test ran. See \`dotnet-test.log\`."
    echo
  fi
  if [ "$html5lib_status" -eq 0 ] && [ -f "$results/html5lib/report-section.md" ]; then
    cat "$results/html5lib/report-section.md"
  else
    echo "## html5lib"
    echo
    echo "The html5lib suite did not run (exit code $html5lib_status). See \`html5lib.log\`."
  fi
  echo
  if [ "$wpt_status" -eq 0 ] && [ -f "$results/wpt/report-section.md" ]; then
    cat "$results/wpt/report-section.md"
  else
    echo "## WPT reftests"
    echo
    echo "The WPT reftests did not run (exit code $wpt_status). See \`wpt.log\`."
  fi
  echo
  if [ "$testharness_status" -eq 0 ] && [ -f "$results/wpt-testharness/report-section.md" ]; then
    cat "$results/wpt-testharness/report-section.md"
  else
    echo "## WPT testharness"
    echo
    echo "The WPT testharness.js pages did not run (exit code $testharness_status). See \`wpt-testharness.log\`."
  fi
  echo
  if [ "$run_test262" -eq 1 ]; then
    if [ "$test262_status" -eq 0 ] && [ -f "$results/test262/report-section.md" ]; then
      cat "$results/test262/report-section.md"
    else
      echo "## test262"
      echo
      echo "The test262 suite did not run (exit code $test262_status). See \`test262.log\`."
    fi
    echo
  fi
  if [ "$run_speedometer" -eq 1 ]; then
    if [ "$speedometer_status" -eq 0 ] && [ -f "$results/speedometer/summary.md" ]; then
      cat "$results/speedometer/summary.md"
    else
      echo "## Speedometer 3"
      echo
      echo "Speedometer did not run (exit code $speedometer_status). See \`speedometer.log\`."
    fi
    echo
  fi
  if [ "$acid2_status" -eq 0 ] && [ -f "$results/acid2/report-section.md" ]; then
    cat "$results/acid2/report-section.md"
  else
    echo "## Acid2"
    echo
    echo "Acid2 did not run (exit code $acid2_status). See \`acid2.log\`."
  fi
  echo
  if [ "$history_status" -eq 0 ] && [ -f "$results/conformance-history/report-section.md" ]; then
    cat "$results/conformance-history/report-section.md"
  else
    echo "## Conformance history"
    echo
    echo "The conformance history did not run (exit code $history_status). See \`conformance-history.log\`."
  fi
  echo
  echo "## Left out"
  echo
  echo "Every test project runs in the agent container (no Docker, no network services, no secrets)."
  # The renderer sandbox's namespace test (#1217) needs unprivileged user namespaces; it is skipped where they are disabled.
  if ! command -v unshare > /dev/null 2>&1 || ! unshare --user --map-root-user --net --pid --fork true > /dev/null 2>&1; then
    echo "Left out by name: \`SandboxTests.Full_sandbox_hides_the_home_folder_from_the_renderer\` (skipped): this machine does not allow unprivileged user namespaces (\`unshare\` fails with \"Operation not permitted\" in the agent container), so renderers run with the seccomp filter only and the mount view that hides \`\$HOME\` cannot be tested. The filter tests (socket and execve fail) run."
  fi
  if [ -n "$gstreamer_missing" ]; then
    echo "Left out by name: \`GStreamerMediaBackendContractTests\` (the media backend contract against the GStreamer backend: a clip generated with \`videotestsrc\` opens, plays, seeks and ends with red frames probed, and a clip whose codec no plugin decodes reports the missing plugin with its installation page): $gstreamer_missing. The unit tests of the bus message mapping and the installation pages run, the contract runs against the test backend, and the missing-plugin hint is shown from a simulated error (\`screenshots/media/missing-plugin.png\`)."
  fi
  echo "Left out by name: \`MediaFoundationBackendContractTests\` (Contracts.Tests): the Media Foundation media backend needs Windows (Media Foundation, Direct3D 11, the H.264 sink writer of its test video); it runs in the Windows job of \`ci/github-actions/ci.yml\`."
  if [ -n "$webgpu_adapter" ]; then
    echo "WebGPU: the GPU contract tests and the \`webgpu\` reference pages ran on the adapter \`$webgpu_adapter\`, found through $webgpu_driver."
  else
    echo "Left out by name: \`ManagedWebEngine.Contracts.Tests.Gpu.WgpuGpuContract\` and \`ManagedWebEngine.Contracts.Tests.Gpu.IpcWgpuGpuContract\` (the WebGPU contract tests against wgpu, directly and through the GPU process's proxies): the engine finds no WebGPU adapter on this machine (no Vulkan or GL driver that wgpu can use, and no SwiftShader of Playwright's Chromium). The WebGPU binding tests (\`GpuTests\`, over a test double) and \`WgpuGpuWithoutAdapterTests\` run, and the \`webgpu\` reference pages are compared with their no-adapter references (\`<page>.no-adapter.png\`)."
  fi
  # WebGL's integration tests (#1220) need Mesa's EGL and GLES (llvmpipe); without them they are skipped.
  if ! ldconfig -p 2> /dev/null | grep -q 'libEGL.so.1' || ! ldconfig -p 2> /dev/null | grep -q 'libGLESv2.so.2'; then
    echo "Left out by name: \`WebGlIntegrationTests\` (skipped: clear, triangle, textured quad, depth test, read back pixels) and \`WebGl2IntegrationTests\` (skipped: VAO draw, uniform buffer, instanced draw, multiple render targets, 3D texture sample, transform feedback capture): this machine has no Mesa EGL and GLES (\`libEGL.so.1\`, \`libGLESv2.so.2\`; the agent container's image does not bring them), so WebGL is off and \`getContext('webgl')\` and \`getContext('webgl2')\` return null, also on the \`webgl\` and \`webgl2\` reference pages. The validation layer's unit tests run against a fake GL. The integration tests run in the Linux CI job (Mesa installed) and on ANGLE in the Windows CI job."
  fi
  echo "The test browser's client page (\`src/Hosts/ManagedWebEngine.Host.Web/wwwroot\`) is not screenshot-tested: the agent container has no browser. Its server is tested over the WebSocket, and the frames it sends go to \`screenshots/web-host/\`."
  echo "Of the conformance suites html5lib tree-construction, the WPT reftests (with and without scripts), the WPT testharness.js pages of \`dom/events\` and Acid2 run here; test262 runs only with \`--test262\` and every WPT testharness.js page only with \`--wpt-testharness-all\` (both nightly), Acid3 (needs JavaScript) comes in its own ticket."
  echo "Acid1 is not vendored: upstream it is the WPT visual test \`css/CSS2/css1/c5526c-display-000.xht\`, which has no reference to compare with, and \`css/CSS2/css1\` is not in the vendored subset."
  echo
  echo "## Rendered reference pages"
  echo
  if [ "$render_ran" -eq 0 ]; then
    echo "The render step did not run: the headless host was not built (see \`dotnet-test.log\`)."
  else
    echo "Every \`tests/reference-pages/<feature>/<page>.html\` rendered by the headless host at 1024x768, full page (log: \`render.log\`)."
    echo
    if [ ${#rendered[@]} -gt 0 ]; then
      for page in "${rendered[@]}"; do echo "- \`screenshots/$page.png\`"; done
    else
      echo "No page was rendered."
    fi
    echo
    if [ ${#render_failed[@]} -gt 0 ]; then
      echo "### Failed to render"
      echo
      for failure in "${render_failed[@]}"; do echo "- $failure"; done
    else
      echo "No page failed to render."
    fi
    echo
    if [ -f "$results/render-compare/report-section.md" ]; then
      cat "$results/render-compare/report-section.md"
    else
      echo "## Render comparison"
      echo
      echo "The render comparison did not run (exit code $compare_status). See \`render-compare.log\`."
    fi
    echo
    echo "## Render timings"
    echo
    echo "Phase durations of each rendered page in ms, from the host's \`--timings\` (one cold process per page, so the numbers include warm-up)."
    echo "Parse: HTML to DOM; style: cascade and computed values; layout; paint: fragments to display list; raster: Skia; total: from the start of the navigation to the written frame (with loading, so more than the sum)."
    echo
    if [ ${#render_timings[@]} -gt 0 ]; then
      echo "| Page | Parse | Style | Layout | Paint | Raster | Total |"
      echo "|---|---:|---:|---:|---:|---:|---:|"
      for row in "${render_timings[@]}"; do echo "$row"; done
    else
      echo "No timings were reported."
    fi
  fi
  echo
  echo "## Screenshots"
  echo
  screenshots=$(cd "$results/screenshots" && find . -name '*.png' | sed 's#^\./##' | sort)
  if [ -n "$screenshots" ]; then
    echo "$screenshots" | sed 's#^#- `screenshots/#; s#$#`#'
  else
    echo "No screenshots were written."
  fi
} > "$report"

exit "$status"
