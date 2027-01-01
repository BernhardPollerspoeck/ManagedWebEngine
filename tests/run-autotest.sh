#!/usr/bin/env bash
# Builds the solution, runs every test project and writes a Markdown summary with the time of every phase, test class
# and test.
# On a ticket branch (HUAIBRIDGE_TEST_SCOPE=ticket with HUAIBRIDGE_CHANGED_FILES, optionally HUAIBRIDGE_TEST_NARROW=1) it
# runs only the part of the suite the changed paths reach (tests/test-scope.sh) and names the test classes that ran in
# <results>/partial-run.txt.
# Usage: tests/run-autotest.sh [--test262] [--wpt-all] [--wpt-testharness-all] [--speedometer] [--real-sites] [--bot-checks]
#        [--acceptance] [--soak-minutes <n>] [--both-engines] [--checks-fail-run] [--checks-history <file>] [--gate] [results-folder]
#        (default results folder: artifacts/autotest)
#   --test262              also runs the test262 suite against the script engine (long; the nightly workflow uses it), against
#                          the own engine Script.IL (test262 (own engine), #1391) and its test/intl402 (test262 intl402 (own
#                          engine), #1410), and its parse-only mode against the own
#                          parser (test262 syntax, #1390).
#   --wpt-all              runs every WPT reftest, the dom/events testharness.js pages (both against their baselines; the
#                          pages also on the own engine Script.IL against baseline-testharness-il.txt, #1473) and
#                          Acid1 and Acid2, whatever changed (about 13 minutes on two cores; nightly, and a ticket that moves a WPT
#                          pass count to update the baselines). Without it a full run takes no WPT step (#1564), and a
#                          ticket branch only the WPT directories the changed paths touch (tests/test-scope.sh, #1282),
#                          within a time budget of 60 s for the WPT steps together (#1433; the pages not reached are
#                          named in report.md); --wpt-all has no budget.
#   --wpt-testharness-all  runs every vendored WPT testharness.js page instead of the dom/events subset (long; nightly);
#                          implies --wpt-all.
#   --speedometer          also runs Speedometer 3 in the engine and in Playwright's Chromium (long; nightly).
#   --real-sites           also renders the sites of tests/real-sites.txt in the engine and in Playwright's Chromium, side
#                          by side (needs network; nightly).
#   --bot-checks           also renders the bot checks and sign-in pages of tests/bot-checks.txt in the engine (also with the
#                          Firefox mask, --firefox-mask) and in Playwright's Chromium (#1389; needs network; nightly, #1583).
#   --acceptance           also runs the acceptance check of real sites (#1490, criterion C of release 1: tests/acceptance-sites.txt,
#                          the steps of every site in the engine and in Chromium; needs network and Chromium; nightly). Its
#                          verdict (passed, failed, or not measurable when a site did not load in both browsers because of the
#                          network) stands at the top of report.md in the section "Nightly checks" and in <results>/acceptance/.
#   --soak-minutes <n>     also runs a short soak run of n minutes (#1465, criterion B of release 1; the nightly workflow uses 45):
#                          4 pages out of process through tests/real-sites.txt and the local test pages, the memory of every
#                          process sampled; verdict (passed or failed, with the reason) in "Nightly checks", the memory curve
#                          in <results>/soak/memory.svg.
#   --both-engines         runs the real sites, the bot checks, the acceptance check, the soak run, Speedometer and every WPT
#                          testharness.js page (with --wpt-testharness-all) once more on the own JavaScript engine Script.IL
#                          (--engine il, #1583; the evidence #1498 asks for before the switch), with their results next to
#                          Jint's in the section "Jint and Script.IL" of report.md (WPT per directory; Speedometer per step
#                          both engines finished, from the step logs both runs then write). Only the nightly workflow uses it:
#                          it doubles those runs (every WPT testharness.js page takes about 105 minutes per engine). The
#                          checks on Script.IL are informational: they never fail the run, also not with --checks-fail-run.
#   --checks-fail-run      a failed --acceptance or --soak-minutes check makes the run exit with 4 (otherwise they have a status
#                          of their own in report.md and never change the exit code; exit code 3 stays the gate's, for the
#                          conformance regressions). A check that did not run counts as failed.
#   --checks-history <f>   the file nightly-checks.tsv of the previous nightly run: this run's verdicts are appended to it and
#                          the last nights go into the section "Nightly checks" (the nightly workflow downloads it).
#   --gate                 passes --gate to every conformance runner (#1499): each compares its run per test with the
#                          list of the tests that passed in its baseline (<baseline>-passed.txt), writes regressions.txt
#                          into its results folder and the gate into its report section, and exits with 3 on a test
#                          that passed in the baseline and now fails or is skipped or left out; the run then exits with
#                          3 too. Meant for the nightly run with --test262 and --wpt-all (a partial WPT run has no
#                          baseline to compare with, so its gate fails). Without it nothing changes.
#                          With --speedometer it also gates Speedometer (#1500): a workload of its baseline.txt that does
#                          not finish, also not on a repetition, is a regression.
#                          The run's section "Rückschritte" in report.md (#1501) gathers the gates of all runners: the
#                          regressions per suite, the newly passed tests (a hint to update the baselines) and the test
#                          classes of dotnet test that ran (<results>/gate/test-classes.txt) and the skipped tests
#                          (<results>/gate/skipped-tests.txt) against their checked-in lists tests/gate-test-classes.txt
#                          and tests/gate-skipped-tests.txt: a listed class that did not run, or a skipped test that is
#                          not listed, is a regression too (<results>/gate/missing-classes.txt, newly-skipped.txt).
#                          Without those lists the run writes them (<results>/gate/) instead of comparing, to be checked
#                          in; with --wpt-testharness-all the step of all pages compares with
#                          baseline-testharness-all-passed.txt (without it only a note) and then writes that list of the
#                          run (--update-baseline, copied to <results>/wpt-testharness/), to be checked in (#1608). tests/bisect-regression.sh then names the commit.
# Exit code 0 means every test passed; any failing test, a failed build or a rendered reference page that differs from
# its committed reference image makes it non-zero.
set -uo pipefail

cd "$(dirname "$0")/.."
run_test262=0
wpt_all=0
testharness_all=0
run_speedometer=0
run_real_sites=0
run_acceptance=0
run_bot_checks=0
both_engines=0
soak_minutes=0
checks_fail_run=0
checks_history_in=""
gate_args=()
while [ $# -gt 0 ]; do
  case "$1" in
    --test262) run_test262=1; shift ;;
    --wpt-all) wpt_all=1; shift ;;
    --wpt-testharness-all) testharness_all=1; wpt_all=1; shift ;;
    --speedometer) run_speedometer=1; shift ;;
    --real-sites) run_real_sites=1; shift ;;
    --acceptance) run_acceptance=1; shift ;;
    --bot-checks) run_bot_checks=1; shift ;;
    --both-engines) both_engines=1; shift ;;
    --soak-minutes)
      if [ $# -lt 2 ] || ! [[ "$2" =~ ^[0-9]+(\.[0-9]+)?$ ]] || ! awk -v m="$2" 'BEGIN { exit !(m > 0) }'; then
        echo "--soak-minutes needs a number of minutes above 0" >&2; exit 2
      fi
      soak_minutes=$2; shift 2 ;;
    --checks-fail-run) checks_fail_run=1; shift ;;
    --checks-history)
      if [ $# -lt 2 ]; then echo "--checks-history needs a file" >&2; exit 2; fi
      checks_history_in=$2; shift 2 ;;
    --gate) gate_args=(--gate); shift ;;
    *) break ;;
  esac
done
results="${1:-artifacts/autotest}"
rm -rf "$results"
mkdir -p "$results/trx" "$results/screenshots"
run_started=$(date +%s)
# Wall-clock seconds of each phase, as "name|seconds", for the "Where the time went" section of report.md.
phases=()
phase_running=0
progress_pid=""
phase_begin() { phase_name=$1; phase_started=$(date +%s); phase_running=1; write_progress_report "running"; }
phase_end() { phases+=("$phase_name|$(($(date +%s) - phase_started))"); phase_running=0; write_progress_report "running"; }

# The time of every test from the TRX files there are so far: <results>/test-times.tsv (class, test, seconds, outcome),
# slowest first.
collect_test_times() {
  local trx
  for trx in "$results"/trx/*.trx; do
    [ -f "$trx" ] || continue
    awk -v RS='<' '
      function attr(name) {
        if (match($0, " " name "=\"[^\"]*\"")) return substr($0, RSTART + length(name) + 3, RLENGTH - length(name) - 4)
        return ""
      }
      function seconds(duration, parts) { split(duration, parts, ":"); return parts[1] * 3600 + parts[2] * 60 + parts[3] }
      /^UnitTestResult / { id = attr("testId"); names[id] = attr("testName"); times[id] = seconds(attr("duration")); outcomes[id] = attr("outcome") }
      /^UnitTest / { test = attr("id") }
      /^TestMethod / { classes[test] = attr("className") }
      END { for (id in times) printf "%s\t%s\t%.3f\t%s\n", classes[id], names[id], times[id], outcomes[id] }
    ' "$trx"
  done | sed 's/&quot;/"/g; s/&apos;/'"'"'/g; s/&lt;/</g; s/&gt;/>/g; s/&amp;/\&/g' | sort -t $'\t' -k3,3 -g -r > "$results/test-times.tsv"
}

# The wall-clock seconds of every test project that has finished (its TRX file's start and finish), slowest first, as
# Markdown table rows; the projects of one dotnet test run side by side, as many as the machine has cores.
test_project_rows() {
  local trx suite start finish
  for trx in "$results"/trx/*.trx; do
    [ -f "$trx" ] || continue
    suite=$(grep -o 'storage="[^"]*"' "$trx" | head -1 | sed -E 's/storage="(.*)"/\1/; s#.*[/\\]##; s/\.dll$//')
    start=$(grep -o '<Times [^>]*' "$trx" | head -1 | sed -E 's/.* start="([^"]*)".*/\1/')
    finish=$(grep -o '<Times [^>]*' "$trx" | head -1 | sed -E 's/.* finish="([^"]*)".*/\1/')
    start=$(date -d "$start" +%s 2> /dev/null) || continue
    finish=$(date -d "$finish" +%s 2> /dev/null) || continue
    printf '%d\t%s\n' "$((finish - start))" "${suite:-unknown}"
  done | sort -g -r | awk -F '\t' '{ printf "| `%s` | %d |\n", $2, $1 }'
}

# The report of a run that has not finished (#1533): written at the start and the end of every phase, every 30 s while
# the tests run, and when the run is stopped (SIGTERM, SIGINT, SIGHUP: a time limit), so a run that times out still leaves
# report.md with the phases so far, the phase it was in, the test projects that finished with their times and the ones
# still running, and the time of every test class and test that finished. The full report at the end replaces it.
write_progress_report() {
  local state=$1 now entry project done_suites
  now=$(date +%s)
  collect_test_times
  done_suites=$(for entry in "$results"/trx/*.trx; do
    [ -f "$entry" ] && grep -o 'storage="[^"]*"' "$entry" | head -1 | sed -E 's/storage="(.*)"/\1/; s#.*[/\\]##; s/\.dll$//'
  done)
  {
    echo "# Automated tests"
    echo
    if [ "$state" = "stopped" ]; then
      echo "Result: **stopped** after $(((now - run_started) / 60)):$(printf '%02d' $(((now - run_started) % 60))) min, in the phase \"${phase_name:-before the build}\" (the run was ended from outside, for example by its time limit). This is the report so far."
    else
      echo "Result: **not finished yet** ($(((now - run_started) / 60)):$(printf '%02d' $(((now - run_started) % 60))) min so far, in the phase \"${phase_name:-before the build}\"). This is the report so far; the full report replaces it when the run ends."
    fi
    echo
    echo "## Where the time went (so far)"
    echo
    echo "| Phase | Seconds |"
    echo "|---|---:|"
    for entry in "${phases[@]}"; do echo "| ${entry%|*} | ${entry##*|} |"; done
    if [ "$phase_running" -eq 1 ]; then
      echo "| ${phase_name} (not finished; started at $(((phase_started - run_started) / 60)):$(printf '%02d' $(((phase_started - run_started) % 60))) min) | at least $((now - phase_started)) |"
    fi
    echo
    if [ -n "${selected_tests[*]:-}" ] && [ -d "$results/trx" ]; then
      echo "### Test projects"
      echo
      echo "Finished, with their wall-clock seconds:"
      echo
      echo "| Test project | Seconds |"
      echo "|---|---:|"
      test_project_rows
      echo
      echo "Not finished:$(for project in "${selected_tests[@]}"; do
        project=$(basename "$project" .csproj)
        [ "$project" = ManagedWebEngine.Host.Wpf.Tests ] && continue
        grep -qx -F "$project" <<< "$done_suites" || printf ' `%s`' "$project"
      done)"
      echo
    fi
    if [ -s "$results/test-times.tsv" ]; then
      echo "### Test classes (finished projects)"
      echo
      echo "| Test class | Tests | Seconds |"
      echo "|---|---:|---:|"
      awk -F '\t' '{ count[$1]++; sum[$1] += $3 } END { for (c in sum) printf "%.3f\t%s\t%d\n", sum[c], c, count[c] }' "$results/test-times.tsv" \
        | sort -g -r | awk -F '\t' '{ printf "| `%s` | %d | %.1f |\n", $2, $3, $1 }'
      echo
      echo "### Slowest tests (finished projects)"
      echo
      echo "| Test | Seconds | Outcome |"
      echo "|---|---:|---|"
      head -50 "$results/test-times.tsv" | awk -F '\t' '{ gsub(/\|/, "\\|", $2); printf "| `%s` | %.2f | %s |\n", $2, $3, $4 }'
      echo
    fi
  } > "$results/report.md.part" 2> /dev/null && mv -f "$results/report.md.part" "$results/report.md"
}
on_stop() {
  trap - TERM INT HUP
  [ -n "${progress_pid:-}" ] && kill "$progress_pid" 2> /dev/null
  write_progress_report "stopped"
  if [ "${scope_mode:-full}" != "full" ]; then cut -f1 "$results/test-times.tsv" | sort -u > "$results/partial-run.txt"; fi
  exit 143
}
trap on_stop TERM INT HUP

# shellcheck source=tests/test-scope.sh
source tests/test-scope.sh
# --wpt-all: every WPT reftest and the default testharness.js pages against their baselines, and Acid1 and Acid2.
if [ "$wpt_all" -eq 1 ]; then
  run_wpt=1
  run_acid2=1
  wpt_prefixes=()
  full_run_without_wpt=0
  build_headless=1
fi
# The projects to build and test: the whole solution in a full run; on a ticket branch a solution of its own with the
# selected test projects, the runners of the steps that run and the headless host only when a step needs it
# (build_headless, tests/test-scope.sh, #1318).
to_root=$(realpath --relative-to="$results" .)
if [ "$scope_mode" = "full" ]; then
  # The whole solution, the Windows-only test projects (tests/test-scope.sh) included: built in the same build, which
  # takes about 45 s less on two cores than building them on their own after it (#1564); their tests run in the Windows
  # CI job, so the test solution below leaves them out.
  solution="$results/full.slnx"
  to_root=$(realpath --relative-to="$results" .)
  sed "s#Path=\"#Path=\"$to_root/#" ManagedWebEngine.slnx > "$solution"
else
  solution="$results/selected.slnx"
  {
    echo "<Solution>"
    for project in "${selected_tests[@]}" \
      tests/ManagedWebEngine.Conformance.History/ManagedWebEngine.Conformance.History.csproj \
      tests/ManagedWebEngine.Conformance.WasmSpec/ManagedWebEngine.Conformance.WasmSpec.csproj; do
      echo "  <Project Path=\"$to_root/$project\" />"
    done
    if [ "$build_headless" -eq 1 ]; then
      echo "  <Project Path=\"$to_root/$headless_project\" />"
    fi
    if [ "$run_html5lib" -eq 1 ]; then
      echo "  <Project Path=\"$to_root/tests/ManagedWebEngine.Conformance.Html5Lib/ManagedWebEngine.Conformance.Html5Lib.csproj\" />"
    fi
    if [ "$run_wpt" -eq 1 ] || [ "$run_acid2" -eq 1 ]; then
      echo "  <Project Path=\"$to_root/tests/ManagedWebEngine.Conformance.Wpt/ManagedWebEngine.Conformance.Wpt.csproj\" />"
    fi
    if [ "$run_render" -eq 1 ]; then
      echo "  <Project Path=\"$to_root/tests/ManagedWebEngine.RenderCompare/ManagedWebEngine.RenderCompare.csproj\" />"
    fi
    if [ "$run_test262" -eq 1 ]; then
      echo "  <Project Path=\"$to_root/tests/ManagedWebEngine.Conformance.Test262/ManagedWebEngine.Conformance.Test262.csproj\" />"
    fi
    echo "</Solution>"
  } > "$solution"
fi

# WPF needs Windows (#1263): the WPF control's tests build here (EnableWindowsTargeting) but run only in the Windows CI
# job, so the test run uses the same solution without that project, left out by name.
wpf_tests=tests/ManagedWebEngine.Host.Wpf.Tests/ManagedWebEngine.Host.Wpf.Tests.csproj
test_solution="$results/test.slnx"
if [ "$scope_mode" = "full" ]; then
  # The Windows-only test projects (tests/test-scope.sh) are left out here too.
  sed -E "s#Path=\"([^\"]*)\"#Path=\"$to_root/\1\"#" ManagedWebEngine.slnx | grep -v "ManagedWebEngine.Host.Wpf.Tests.csproj" \
    | grep -v -F -f <(printf '%s\n' "${windows_only_tests[@]}") > "$test_solution"
else
  grep -v "ManagedWebEngine.Host.Wpf.Tests.csproj" "$solution" > "$test_solution"
fi
runnable_tests=0
for project in "${selected_tests[@]}"; do
  [ "$project" != "$wpf_tests" ] && runnable_tests=$((runnable_tests + 1))
done

# Build once; the test run and every runner below use the build (--no-build).
phase_begin "Build (Release)"
dotnet build "$solution" -c Release -v quiet 2>&1 | tee "$results/build.log"
build_status=${PIPESTATUS[0]}
# The Windows-only test projects (the WinForms web view, #1264; the WPF inspector, #1265; the WinForms inspector, #1266)
# build here too; their tests run in the Windows CI job. A full run builds them with the solution above.
[ "$scope_mode" = "full" ] && windows_separate_builds=() || windows_separate_builds=("${windows_tests_built[@]}")
for project in "${windows_separate_builds[@]}"; do
  dotnet build "$project" -c Release -v quiet 2>&1 | tee -a "$results/build.log"
  if [ "${PIPESTATUS[0]}" -ne 0 ] && [ "$build_status" -eq 0 ]; then build_status=1; fi
done
phase_end
# Tests that render write their PNGs below this folder (<results>/screenshots/<feature>/<case>.png).
export MANAGEDWEBENGINE_SCREENSHOTS="$(cd "$results/screenshots" && pwd)"
# Tests that measure write Markdown table rows below this folder; report.md collects them (BlazorTests: blazor-*.md).
mkdir -p "$results/reports"
export MANAGEDWEBENGINE_REPORTS="$(cd "$results/reports" && pwd)"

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
# The capture backend's contract tests on the test device (#1505) need GStreamer with the test sources and the elements of
# the capture pipelines (base plugins); asked the same way, and left out by name where one is missing.
capture_missing=""
if ! command -v gst-inspect-1.0 > /dev/null 2>&1; then
  capture_missing="gst-inspect-1.0 is not installed, so GStreamer and its elements cannot be checked"
else
  for element in appsink capsfilter videotestsrc audiotestsrc videoconvert videoscale videorate audioconvert audioresample; do
    if ! gst-inspect-1.0 --exists "$element" > /dev/null 2>&1; then
      capture_missing="${capture_missing:+$capture_missing, }\`$element\`"
    fi
  done
  if [ -n "$capture_missing" ]; then capture_missing="these GStreamer elements are missing: $capture_missing"; fi
fi
if [ -n "$capture_missing" ]; then
  left_out+=(--filter-not-class "ManagedWebEngine.Contracts.Tests.Media.GStreamerCaptureBackendContractTests")
fi
# The AOT Blazor tests (#1313) publish the template app with RunAOTCompilation, which needs the wasm-tools workload
# (with Emscripten; installing it needs network). Where it is not installed they are left out by name, and report.md says why.
wasm_tools_missing=""
if ! dotnet workload list 2> /dev/null | grep -Eq '^wasm-tools[[:space:]]'; then
  wasm_tools_missing=1
  left_out+=(--filter-not-class "ManagedWebEngine.Host.Headless.Tests.AotBlazorTests"
    --filter-not-class "ManagedWebEngine.Host.Headless.Tests.OutOfProcessAotBlazorTests")
fi
# The GPU contract tests (#1219) need a WebGPU adapter. tests/webgpu-probe.sh asks the engine (built first for that)
# whether wgpu finds one, with a driver of the machine or with Playwright's SwiftShader; without one they are left out by
# name, and report.md says why. A partial run that does not build the headless host (build_headless=0: no render step,
# no WPT or Acid2, no selected test project that references the headless host or the WebGPU backend) needs no probe and
# runs none (#1318); report.md says so.
if [ "$build_headless" -eq 1 ]; then
  phase_begin "Start (environment probes: GStreamer, WebGPU adapter)"
else
  phase_begin "Start (environment probes: GStreamer; WebGPU probe not needed)"
fi
headless="src/Hosts/ManagedWebEngine.Host.Headless/bin/Release/net11.0/ManagedWebEngine.Host.Headless.dll"
webgpu_adapter=""
webgpu_driver=""
if [ "$build_headless" -eq 1 ] && [ -f "$headless" ]; then
  # shellcheck source=tests/webgpu-probe.sh
  source tests/webgpu-probe.sh
fi
if [ "$build_headless" -eq 1 ] && [ -z "$webgpu_adapter" ]; then
  export MANAGEDWEBENGINE_REFERENCE_VARIANT=no-adapter
  left_out+=(--filter-not-class "ManagedWebEngine.Contracts.Tests.Gpu.WgpuGpuContract")
  left_out+=(--filter-not-class "ManagedWebEngine.Contracts.Tests.Gpu.IpcWgpuGpuContract")
fi
phase_end

phase_begin "Tests (dotnet test)"
if [ "$build_status" -ne 0 ]; then
  status=$build_status
  echo "The build failed (exit code $build_status), no test ran. See build.log." | tee "$results/dotnet-test.log"
elif [ "$runnable_tests" -eq 0 ]; then
  status=0
  echo "No test project that runs on Linux is reached by the changed paths." | tee "$results/dotnet-test.log"
else
  # The report so far every 30 s while the tests run (write_progress_report): the projects that finished and the ones
  # still running, should the run be stopped in the middle of the tests.
  # It ends with the run, also when the run is killed (kill -0 on the run's own process).
  (trap - TERM INT HUP; while sleep 30 && kill -0 $$ 2> /dev/null; do write_progress_report "running"; done) &
  progress_pid=$!
  dotnet test --solution "$test_solution" -c Release --no-build --no-ansi --no-progress \
    --results-directory "$results/trx" --report-xunit-trx \
    "${left_out[@]}" 2>&1 | tee "$results/dotnet-test.log"
  status=${PIPESTATUS[0]}
  kill "$progress_pid" 2> /dev/null
  wait "$progress_pid" 2> /dev/null
  progress_pid=""
fi
phase_end

# dotnet test has built the whole solution in Release, the console programs below included, so they run with
# --no-build instead of checking the build again each time.

# The html5lib tree-construction suite: its numbers go into report.md, its failures never change the exit code without --gate.
# A step the changed paths of a ticket branch do not reach is left out; its status is "skipped".
html5lib_status=skipped
if [ "$run_html5lib" -eq 1 ]; then
  phase_begin "html5lib tree-construction"
  dotnet run --project tests/ManagedWebEngine.Conformance.Html5Lib -c Release --no-build -- "${gate_args[@]}" \
    tests/data/html5lib-tests/tree-construction "$results/html5lib" tests/ManagedWebEngine.Conformance.Html5Lib/baseline.txt \
    2>&1 | tee "$results/html5lib.log"
  html5lib_status=${PIPESTATUS[0]}
  phase_end
fi

# The time budget of the WPT steps together (#1433; the own engine's testharness run too, #1564). Without --wpt-all only
# a ticket branch's run has WPT steps (a full run takes none, #1564); they share 60 s, since the ticket run's build and
# tests take most of its 10 minutes. Once the budget is used up, a step starts no further page, and its report section
# names the pages it did not reach (they run nightly and with --wpt-all). WPT pages that stall in the runner (#1421)
# would otherwise make a ticket run take too long. --wpt-all runs every page without a budget.
wpt_budget_seconds=60
wpt_budget_args=()
if [ "$wpt_all" -eq 0 ]; then wpt_budget_args=(--budget "$wpt_budget_seconds"); fi

# The WPT reftests (with and without scripts): rendered by the headless host, numbers into report.md, never the exit code without --gate.
# On a ticket branch only the changed WPT directories run (wpt_prefixes, tests/test-scope.sh), not compared with the
# baseline ("-").
if [ ${#wpt_prefixes[@]} -gt 0 ]; then
  reftest_args=(- "${wpt_prefixes[@]}")
else
  reftest_args=(tests/ManagedWebEngine.Conformance.Wpt/baseline.txt)
fi
wpt_status=skipped
if [ "$run_wpt" -eq 1 ]; then
  phase_begin "WPT reftests"
  wpt_started=$(date +%s)
  dotnet run --project tests/ManagedWebEngine.Conformance.Wpt -c Release --no-build -- \
    "${wpt_budget_args[@]}" "${gate_args[@]}" tests/data/wpt "$results/wpt" "${reftest_args[@]}" \
    2>&1 | tee "$results/wpt.log"
  wpt_status=${PIPESTATUS[0]}
  phase_end
  # The testharness step gets what the reftests left of the budget.
  if [ "$wpt_all" -eq 0 ]; then
    left=$((wpt_budget_seconds - ($(date +%s) - wpt_started)))
    wpt_budget_args=(--budget "$((left > 0 ? left : 0))")
  fi
fi

# The WPT testharness.js pages: run in the headless engine, their results read from the console, passed subtests out of
# all subtests into report.md, never the exit code without --gate. The default run takes dom/events/ (a few minutes on two cores) with
# its baseline; --wpt-testharness-all (nightly) runs every vendored testharness.js page against the baseline of all.
testharness_gate_args=("${gate_args[@]}")
testharness_list_written=0
if [ "$testharness_all" -eq 1 ]; then
  testharness_args=(tests/ManagedWebEngine.Conformance.Wpt/baseline-testharness-all.txt)
  # --gate (#1499, #1501, #1608): the step compares with the list of the passed subtests of all pages (without the list,
  # or for the pages it does not hold yet, the gate only notes it) and then writes the list of this run (--update-baseline),
  # which is checked in from <results>/wpt-testharness/ (CLAUDE.md, "Updating the baselines").
  if [ ${#gate_args[@]} -gt 0 ]; then
    testharness_gate_args=(--gate --update-baseline)
    testharness_list_written=1
  fi
elif [ ${#wpt_prefixes[@]} -gt 0 ]; then
  # On a ticket branch: the pages of the changed WPT directories; the baseline of dom/events/ only when that is all.
  if [ "${wpt_prefixes[*]}" = "dom/events/" ]; then
    testharness_args=(tests/ManagedWebEngine.Conformance.Wpt/baseline-testharness.txt dom/events/)
  else
    testharness_args=(- "${wpt_prefixes[@]}")
  fi
else
  testharness_args=(tests/ManagedWebEngine.Conformance.Wpt/baseline-testharness.txt dom/events/)
fi
testharness_status=skipped
if [ "$run_wpt" -eq 1 ]; then
  phase_begin "WPT testharness.js pages"
  dotnet run --project tests/ManagedWebEngine.Conformance.Wpt -c Release --no-build -- \
    "${wpt_budget_args[@]}" "${testharness_gate_args[@]}" --testharness tests/data/wpt "$results/wpt-testharness" "${testharness_args[@]}" \
    2>&1 | tee "$results/wpt-testharness.log"
  testharness_status=${PIPESTATUS[0]}
  if [ "$testharness_list_written" -eq 1 ] && [ -f tests/ManagedWebEngine.Conformance.Wpt/baseline-testharness-all-passed.txt ]; then
    cp tests/ManagedWebEngine.Conformance.Wpt/baseline-testharness-all.txt tests/ManagedWebEngine.Conformance.Wpt/baseline-testharness-all-passed.txt \
      "$results/wpt-testharness/"
  elif [ "$testharness_list_written" -eq 1 ]; then
    testharness_status=3
  fi
  phase_end
  # The own engine's step below gets what both steps left of the budget (#1533, #1564: it was the only WPT step without one).
  if [ "$wpt_all" -eq 0 ]; then
    left=$((wpt_budget_seconds - ($(date +%s) - wpt_started)))
    wpt_budget_args=(--budget "$((left > 0 ? left : 0))")
  fi
fi

# The dom/events testharness.js pages once more on the own engine Script.IL (#1473), against its own baseline: whenever the
# step above takes them against their baseline, and with --wpt-all. Its pages fail fast while the own engine has no DOM core
# yet (about half a minute); numbers into report.md, never the exit code without --gate. Without --wpt-all it runs within
# what the two steps above left of the WPT budget (#1533, #1564), as they are: outside it, it made a review package's full
# run exceed its 20 minutes; the pages it does not reach run nightly.
testharness_il_status=skipped
if [ "$run_wpt" -eq 1 ] && { [ "$wpt_all" -eq 1 ] || [ "${testharness_args[0]}" = tests/ManagedWebEngine.Conformance.Wpt/baseline-testharness.txt ]; }; then
  phase_begin "WPT testharness.js pages (own engine)"
  dotnet run --project tests/ManagedWebEngine.Conformance.Wpt -c Release --no-build -- \
    "${wpt_budget_args[@]}" "${gate_args[@]}" --engine il --testharness tests/data/wpt "$results/wpt-testharness-il" \
    tests/ManagedWebEngine.Conformance.Wpt/baseline-testharness-il.txt dom/events/ \
    2>&1 | tee "$results/wpt-testharness-il.log"
  testharness_il_status=${PIPESTATUS[0]}
  phase_end
fi

# Every vendored testharness.js page on Script.IL too (#1583), only with --wpt-testharness-all and --both-engines (nightly):
# about 105 minutes, numbers next to Jint's per directory in the section "Jint and Script.IL" of report.md. No baseline of
# all pages on the own engine yet, so it is not gated; the gated dom/events step above stays.
testharness_all_il_status=skipped
if [ "$run_wpt" -eq 1 ] && [ "$testharness_all" -eq 1 ] && [ "$both_engines" -eq 1 ]; then
  phase_begin "WPT testharness.js pages, all (own engine)"
  dotnet run --project tests/ManagedWebEngine.Conformance.Wpt -c Release --no-build -- \
    --engine il --testharness tests/data/wpt "$results/wpt-testharness-all-il" - \
    2>&1 | tee "$results/wpt-testharness-all-il.log"
  testharness_all_il_status=${PIPESTATUS[0]}
  phase_end
fi

# The WebAssembly spec tests (every .wast file of tests/data/wasm-spec) against IWasmEngine (the own compiler), in every
# run, partial runs included (a few seconds): numbers into report.md, never the exit code without --gate.
phase_begin "WebAssembly spec tests"
dotnet run --project tests/ManagedWebEngine.Conformance.WasmSpec -c Release --no-build -- "${gate_args[@]}" \
  tests/data/wasm-spec "$results/wasm-spec" tests/ManagedWebEngine.Conformance.WasmSpec/baseline.txt \
  2>&1 | tee "$results/wasm-spec.log"
wasmspec_status=${PIPESTATUS[0]}
phase_end

# test262 against IScriptEngine (Jint), only with --test262: numbers into report.md, never the exit code without --gate.
test262_status=0
test262_parser_status=0
test262_il_status=0
test262_intl402_status=0
if [ "$run_test262" -eq 1 ]; then
  phase_begin "test262"
  dotnet run --project tests/ManagedWebEngine.Conformance.Test262 -c Release --no-build -- "${gate_args[@]}" \
    tests/data/test262 "$results/test262" tests/ManagedWebEngine.Conformance.Test262/baseline.txt \
    2>&1 | tee "$results/test262.log"
  test262_status=${PIPESTATUS[0]}
  phase_end
  # The parse-only mode of the own parser (#1390): every test file parsed with the goal its flags give.
  phase_begin "test262 syntax (own parser)"
  dotnet run --project tests/ManagedWebEngine.Conformance.Test262 -c Release --no-build -- "${gate_args[@]}" --parser \
    tests/data/test262 "$results/test262-parser" tests/ManagedWebEngine.Conformance.Test262/baseline-parser.txt \
    2>&1 | tee "$results/test262-parser.log"
  test262_parser_status=${PIPESTATUS[0]}
  phase_end
  # The same suite against the own engine Script.IL (#1391), with its own skip list and baseline.
  phase_begin "test262 (own engine)"
  dotnet run --project tests/ManagedWebEngine.Conformance.Test262 -c Release --no-build -- "${gate_args[@]}" --engine il \
    tests/data/test262 "$results/test262-il" tests/ManagedWebEngine.Conformance.Test262/baseline-il.txt \
    2>&1 | tee "$results/test262-il.log"
  test262_il_status=${PIPESTATUS[0]}
  phase_end
  # test/intl402 against the own engine's Intl on .NET globalization (#1410), an extra row with its own baseline.
  phase_begin "test262 intl402 (own engine)"
  dotnet run --project tests/ManagedWebEngine.Conformance.Test262 -c Release --no-build -- "${gate_args[@]}" --engine il --intl402 \
    tests/data/test262 "$results/test262-intl402" tests/ManagedWebEngine.Conformance.Test262/baseline-intl402.txt \
    2>&1 | tee "$results/test262-intl402.log"
  test262_intl402_status=${PIPESTATUS[0]}
  phase_end
fi

# Speedometer 3 (tests/data/speedometer), only with --speedometer: each default workload in a fresh page of the engine and
# of Playwright's Chromium (when installed), from a local server; scores and per-workload results into report.md, never
# the exit code without --gate (#1500: with it a workload of its baseline that does not pass makes the exit code 3).
# With --both-engines (#1583) both runs keep the step parts each workload finished (--steps: read with every result poll,
# every 500 ms, and once more after the result) and the workloads run once more on Script.IL (ungated: the baseline is
# Jint's); the steps both engines finished are compared in speedometer/engines.md.
speedometer_status=0
speedometer_il_status=skipped
speedometer_step_args=()
if [ "$both_engines" -eq 1 ]; then speedometer_step_args=(--steps); fi
if [ "$run_speedometer" -eq 1 ]; then
  phase_begin "Speedometer 3"
  dotnet run --project tests/ManagedWebEngine.Benchmarks.Speedometer -c Release -- \
    tests/data/speedometer "$results/speedometer" "${gate_args[@]}" "${speedometer_step_args[@]}" \
    2>&1 | tee "$results/speedometer.log"
  speedometer_status=${PIPESTATUS[0]}
  phase_end
  if [ "$both_engines" -eq 1 ]; then
    phase_begin "Speedometer 3 (own engine)"
    dotnet run --project tests/ManagedWebEngine.Benchmarks.Speedometer -c Release --no-build -- \
      tests/data/speedometer "$results/speedometer-il" --engine il "${speedometer_step_args[@]}" \
      2>&1 | tee "$results/speedometer-il.log"
    speedometer_il_status=${PIPESTATUS[0]}
    dotnet run --project tests/ManagedWebEngine.Benchmarks.Speedometer -c Release --no-build -- \
      --compare-engines "$results/speedometer" "$results/speedometer-il" "$results/speedometer/engines.md" \
      2>&1 | tee -a "$results/speedometer-il.log"
    phase_end
  fi
fi

# The real-site check (tests/real-sites.txt), only with --real-sites: each site in a fresh engine and a fresh page of
# Playwright's Chromium (when installed), over the network; the summary with both screenshots side by side into report.md,
# never the exit code.
real_sites_status=0
real_sites_il_status=skipped
if [ "$run_real_sites" -eq 1 ]; then
  phase_begin "Real sites"
  dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- \
    tests/real-sites.txt "$results/real-sites" \
    2>&1 | tee "$results/real-sites.log"
  real_sites_status=${PIPESTATUS[0]}
  phase_end
  if [ "$both_engines" -eq 1 ]; then
    phase_begin "Real sites (own engine)"
    dotnet run --project tests/ManagedWebEngine.RealSites -c Release --no-build -- \
      tests/real-sites.txt "$results/real-sites-il" --engine il \
      2>&1 | tee "$results/real-sites-il.log"
    real_sites_il_status=${PIPESTATUS[0]}
    phase_end
  fi
fi

# The bot checks (tests/bot-checks.txt, #1389), only with --bot-checks: each page in the engine, once more with the Firefox
# mask for its site, and in Chromium, with 8 s to settle (the challenges take their time); with --both-engines also on
# Script.IL (#1583). The summary into report.md, never the exit code.
bot_checks_status=skipped
bot_checks_il_status=skipped
if [ "$run_bot_checks" -eq 1 ]; then
  phase_begin "Bot checks"
  dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- \
    tests/bot-checks.txt "$results/bot-checks" --firefox-mask --settle-seconds 8 \
    2>&1 | tee "$results/bot-checks.log"
  bot_checks_status=${PIPESTATUS[0]}
  phase_end
  if [ "$both_engines" -eq 1 ]; then
    phase_begin "Bot checks (own engine)"
    dotnet run --project tests/ManagedWebEngine.RealSites -c Release --no-build -- \
      tests/bot-checks.txt "$results/bot-checks-il" --firefox-mask --settle-seconds 8 --engine il \
      2>&1 | tee "$results/bot-checks-il.log"
    bot_checks_il_status=${PIPESTATUS[0]}
    phase_end
  fi
fi

# The acceptance check of real sites (tests/acceptance-sites.txt, #1502), only with --acceptance: every site in a fresh engine
# and in Playwright's Chromium, over the network, with its steps; verdict.txt (passed, failed or not measurable, with the
# reason) goes to the section "Nightly checks" of report.md, never the exit code without --checks-fail-run.
acceptance_status=skipped
if [ "$run_acceptance" -eq 1 ]; then
  phase_begin "Acceptance of real sites"
  dotnet run --project tests/ManagedWebEngine.RealSites -c Release -- \
    tests/acceptance-sites.txt "$results/acceptance" --acceptance \
    2>&1 | tee "$results/acceptance.log"
  acceptance_status=${PIPESTATUS[0]}
  phase_end
fi
acceptance_il_status=skipped
if [ "$run_acceptance" -eq 1 ] && [ "$both_engines" -eq 1 ]; then
  phase_begin "Acceptance of real sites (own engine)"
  dotnet run --project tests/ManagedWebEngine.RealSites -c Release --no-build -- \
    tests/acceptance-sites.txt "$results/acceptance-il" --acceptance --engine il \
    2>&1 | tee "$results/acceptance-il.log"
  acceptance_il_status=${PIPESTATUS[0]}
  phase_end
fi

# The short soak run (#1465, #1502), only with --soak-minutes: 4 pages out of process for that many minutes through the
# real sites and the local test pages, the crash check at half time; verdict.txt (passed or failed, with the reason) and the
# memory curve (memory.svg), never the exit code without --checks-fail-run. The warm-up is a third of the run, at most 10 min.
soak_status=skipped
if [ "$soak_minutes" != 0 ]; then
  phase_begin "Soak run ($soak_minutes min)"
  soak_warmup=$(awk -v m="$soak_minutes" 'BEGIN { w = m / 3; if (w > 10) w = 10; print w }')
  dotnet run --project tests/ManagedWebEngine.Soak -c Release -- \
    tests/real-sites.txt "$results/soak" --tabs 4 --minutes "$soak_minutes" --warmup-minutes "$soak_warmup" \
    2>&1 | tee "$results/soak.log"
  soak_status=${PIPESTATUS[0]}
  phase_end
fi
soak_il_status=skipped
if [ "$soak_minutes" != 0 ] && [ "$both_engines" -eq 1 ]; then
  phase_begin "Soak run ($soak_minutes min, own engine)"
  dotnet run --project tests/ManagedWebEngine.Soak -c Release --no-build -- \
    tests/real-sites.txt "$results/soak-il" --tabs 4 --minutes "$soak_minutes" --warmup-minutes "$soak_warmup" --engine il \
    2>&1 | tee "$results/soak-il.log"
  soak_il_status=${PIPESTATUS[0]}
  phase_end
fi

# Acid1 (#1602): test5526c.htm and reference.html (the W3C's reference rendering) of tests/data/acid/acid1, as Acid2 below;
# it runs whenever Acid2 runs (run_acid2 of tests/test-scope.sh stands for both).
acid1_status=skipped
if [ "$run_acid2" -eq 1 ]; then
  phase_begin "Acid1"
  dotnet run --project tests/ManagedWebEngine.Conformance.Wpt -c Release --no-build -- \
    "${gate_args[@]}" --acid1 tests/data/acid/acid1 "$results/acid1" "$results/screenshots/acid" \
    tests/ManagedWebEngine.Conformance.Wpt/baseline-acid1.txt \
    2>&1 | tee "$results/acid1.log"
  acid1_status=${PIPESTATUS[0]}
  phase_end
fi

# Acid2: test.html#top and reference.html of tests/data/acid/acid2 from the WPT runner's local server, compared pixel by
# pixel; both PNGs go to <results>/screenshots/acid/, the line "Acid2: passed" or "failed (N differing pixels)" into
# report.md, never the exit code without --gate.
acid2_status=skipped
if [ "$run_acid2" -eq 1 ]; then
  phase_begin "Acid2"
  dotnet run --project tests/ManagedWebEngine.Conformance.Wpt -c Release --no-build -- \
    "${gate_args[@]}" --acid2 tests/data/acid/acid2 "$results/acid2" "$results/screenshots/acid" \
    tests/ManagedWebEngine.Conformance.Wpt/baseline-acid2.txt \
    2>&1 | tee "$results/acid2.log"
  acid2_status=${PIPESTATUS[0]}
  phase_end
fi

# Acid3 (#1603): test.html of tests/data/acid/acid3 from the WPT runner's local server, no network; the runner waits until
# its 100 subtests ran (or 90 s passed) and reads the score and the failed subtests. It runs with Acid2 (the same scope:
# tests/test-scope.sh). The line "Acid3: N of 100" and the failed subtests go into report.md, the final view to
# <results>/screenshots/acid/acid3.png; never the exit code without --gate.
acid3_status=skipped
if [ "$run_acid2" -eq 1 ]; then
  phase_begin "Acid3"
  dotnet run --project tests/ManagedWebEngine.Conformance.Wpt -c Release --no-build -- \
    "${gate_args[@]}" --acid3 tests/data/acid/acid3 "$results/acid3" "$results/screenshots/acid" \
    tests/ManagedWebEngine.Conformance.Wpt/baseline-acid3.txt \
    2>&1 | tee "$results/acid3.log"
  acid3_status=${PIPESTATUS[0]}
  phase_end
fi

# Render step: every tests/reference-pages/<feature>/<page>.html through the headless host to
# <results>/screenshots/<feature>/<page>.png (1024x768, full page), one process per page, as many at once as the machine
# has cores. A page that fails to render is listed in report.md but does not change the exit code. On a ticket branch
# whose changes reach only some reference pages, only their feature folders render.
# With --timings the host prints one line of phase timings per page; they go into the "Render timings" table.
# The shots are independent cold processes, so they run side by side, as many at a time as the machine has cores
# (nproc); their results are collected in page order afterwards, so report.md and render.log keep the same order.
headless="src/Hosts/ManagedWebEngine.Host.Headless/bin/Release/net11.0/ManagedWebEngine.Host.Headless.dll"
rendered=()
render_failed=()
render_timings=()
render_ran=0
# Renders one shot: <page> <feature> <shot name> <animation time or empty>; leaves its output and status in
# <results>/render-shots/.
render_shot() {
  local page=$1 feature=$2 shot_name=$3 time=$4 message state extra=()
  if [ -n "$time" ]; then extra=(--animation-time "$time"); fi
  if message=$(timeout 120 dotnet "$headless" render "$page" --out "$results/screenshots/$feature/$shot_name.png" \
    --width 1024 --height 768 --full-page --timings "${extra[@]}" 2>&1); then state=ok; else state=failed; fi
  printf '%s\n' "$message" > "$results/render-shots/$feature--$shot_name.log"
  echo "$state" > "$results/render-shots/$feature--$shot_name.status"
}
if [ "$run_render" -eq 1 ] && [ -f "$headless" ]; then
  phase_begin "Render reference pages"
  render_ran=1
  mkdir -p "$results/render-shots"
  : > "$results/render.log"
  shots_file="$results/render-shots/shots.tsv"
  : > "$shots_file"
  while IFS= read -r page; do
    feature=$(basename "$(dirname "$page")")
    name=$(basename "$page" .html)
    if [ ${#render_features[@]} -gt 0 ] && [[ " ${render_features[*]} " != *" $feature "* ]]; then continue; fi
    mkdir -p "$results/screenshots/$feature"
    # The animations pages (1 s animations) are shown at fixed times: 0 ms, 500 ms (50 %) and 1000 ms (end), as
    # <page>-0.png, <page>-50.png and <page>-end.png (--animation-time, #1184); every other page once, as <page>.png.
    if [ "$feature" = "animations" ]; then
      printf '%s\t%s\t%s\t%s\n' "$page" "$feature" "$name-0" 0 "$page" "$feature" "$name-50" 500 \
        "$page" "$feature" "$name-end" 1000 >> "$shots_file"
    else
      printf '%s\t%s\t%s\t\n' "$page" "$feature" "$name" >> "$shots_file"
    fi
  done < <(find tests/reference-pages -mindepth 2 -maxdepth 2 -name '*.html' | sort)
  export results headless
  export -f render_shot
  tr '\t' '\n' < "$shots_file" | xargs -d '\n' -n 4 -P "$(nproc)" bash -c 'render_shot "$1" "$2" "$3" "$4"' _
  while IFS=$'\t' read -r page feature shot_name time; do
    message=$(cat "$results/render-shots/$feature--$shot_name.log" 2> /dev/null)
    if [ "$(cat "$results/render-shots/$feature--$shot_name.status" 2> /dev/null)" = "ok" ]; then
      rendered+=("$feature/$shot_name")
      # "timings parse=1.2 style=3.4 layout=5.6 paint=0.7 raster=2.1 total=40.3" -> "| page | 1.2 | 3.4 | 5.6 | 0.7 | 2.1 | 40.3 |"
      timings=$(echo "$message" | grep -m1 '^timings ' | sed -E 's/^timings parse=([^ ]*) style=([^ ]*) layout=([^ ]*) paint=([^ ]*) raster=([^ ]*) total=([^ ]*)$/| \1 | \2 | \3 | \4 | \5 | \6 |/')
      if [ -n "$timings" ]; then render_timings+=("| $feature/$shot_name $timings"); fi
    else
      render_failed+=("$feature/$shot_name: $(echo "$message" | head -1)")
    fi
    echo "$message" >> "$results/render.log"
  done < "$shots_file"
  rm -rf "$results/render-shots"
  phase_end
fi

# Render comparison: every rendered page against its committed reference tests/reference-pages/<feature>/<page>.png.
# A changed page makes the run fail (a changed rendering must be accepted on purpose with tests/update-references.sh);
# a page without a reference is reported as new and does not. Diff images go to <results>/screenshots/diff/.
# When only some feature folders rendered (a ticket run), only those are compared: a copy of them is handed over.
compare_status=0
if [ "$render_ran" -eq 1 ]; then
  phase_begin "Render comparison"
  compare_pages=tests/reference-pages
  if [ ${#render_features[@]} -gt 0 ]; then
    compare_pages="$results/render-compare-pages"
    mkdir -p "$compare_pages"
    for feature in "${render_features[@]}"; do cp -r "tests/reference-pages/$feature" "$compare_pages/"; done
  fi
  dotnet run --project tests/ManagedWebEngine.RenderCompare -c Release --no-build -- \
    "$compare_pages" "$results/screenshots" "$results/screenshots/diff" "$results/render-compare" \
    2>&1 | tee "$results/render-compare.log"
  compare_status=${PIPESTATUS[0]}
  if [ ${#render_features[@]} -gt 0 ]; then rm -rf "$compare_pages"; fi
  if [ "$status" -eq 0 ] && [ "$compare_status" -ne 0 ]; then status=$compare_status; fi
  phase_end
fi

# Conformance history: the passed share of every suite over time, from the git history of tests/*/baseline.txt, to
# <results>/conformance-history.csv and <results>/conformance-history/<suite>.svg. Without history (a shallow clone) it
# says so in report.md; it never changes the exit code.
phase_begin "Conformance history"
dotnet run --project tests/ManagedWebEngine.Conformance.History -c Release --no-build -- . "$results" \
  2>&1 | tee "$results/conformance-history.log"
history_status=${PIPESTATUS[0]}
phase_end

# --gate (#1499): a conformance runner that found a regression against its per-test baseline exits with 3, and so does
# the run (its report section still goes into report.md).
gate_status=0
if [ ${#gate_args[@]} -gt 0 ]; then
  for runner_status in "$html5lib_status" "$wpt_status" "$testharness_status" "$testharness_il_status" "$wasmspec_status" "$test262_status" \
    "$test262_parser_status" "$test262_il_status" "$test262_intl402_status" "$acid1_status" "$acid2_status" "$acid3_status" "$speedometer_status"; do
    if [ "$runner_status" = 3 ]; then gate_status=3; fi
  done
  if [ "$status" -eq 0 ] && [ "$gate_status" -ne 0 ]; then status=$gate_status; fi
fi
# The verdicts of the acceptance check and the soak run (#1502): <check folder>/verdict.txt, "<status><TAB><reason>" (the
# programs write it; without it the check did not run). They have a status of their own: the exit code stays as it is,
# except with --checks-fail-run, where a failed check or one that did not run makes it 4 (3 stays the gate's).
checks=()
checks_failed=0
nightly_date=$(date -u +%Y-%m-%d)
nightly_commit=$(git rev-parse --short HEAD 2> /dev/null || echo unknown)
# A fourth argument "informational" (the checks on Script.IL, #1583): in the table and the history, but never a failure of the run.
add_check() {
  local label=$1 folder=$2 check_status=$3 informational=${4:-} verdict_status verdict_reason
  [ "$check_status" = skipped ] && return
  if [ -f "$results/$folder/verdict.txt" ]; then
    IFS=$'\t' read -r verdict_status verdict_reason < "$results/$folder/verdict.txt"
  else
    verdict_status="did not run"
    verdict_reason="exit code $check_status, no verdict: see \`$folder.log\`"
  fi
  case "$verdict_status" in passed | "not measurable") ;; *) [ -n "$informational" ] || checks_failed=1 ;; esac
  checks+=("$label|$verdict_status|$verdict_reason")
}
add_check "Acceptance of real sites (C)" acceptance "$acceptance_status"
add_check "Soak run (B)" soak "$soak_status"
add_check "Acceptance of real sites on Script.IL (C)" acceptance-il "$acceptance_il_status" informational
add_check "Soak run on Script.IL (B)" soak-il "$soak_il_status" informational
if [ "$checks_fail_run" -eq 1 ] && [ "$checks_failed" -eq 1 ] && [ "$status" -eq 0 ]; then status=4; fi
# The history: the previous nights' verdicts from --checks-history, this run's appended; the last 200 rows are kept.
if [ ${#checks[@]} -gt 0 ]; then
  {
    if [ -n "$checks_history_in" ] && [ -f "$checks_history_in" ]; then cat "$checks_history_in"; fi
    for row in "${checks[@]}"; do
      IFS='|' read -r check_label check_status check_reason <<< "$row"
      printf '%s\t%s\t%s\t%s\t%s\n' "$nightly_date" "$nightly_commit" "${check_label% (*}" "$check_status" "${check_reason//$'\t'/ }"
    done
  } | tail -n 200 > "$results/nightly-checks.tsv"
fi
run_seconds=$(($(date +%s) - run_started))

# The time of every test from the TRX files: <results>/test-times.tsv (class, test, seconds, outcome), slowest first.
shopt -s nullglob
trx_files=("$results"/trx/*.trx)
collect_test_times
# --gate (#1501): the test classes that ran (a test of them that was not skipped) and the skipped tests, compared with their
# checked-in lists: a listed class that did not run (a longer --filter-not-class list, a project left out, a class
# removed) or a skipped test that is not listed is a regression too. A ticket that does that on purpose edits the lists.
# Without the lists the run only writes its own, to be checked in.
gate_classes_compared=0
if [ ${#gate_args[@]} -gt 0 ]; then
  mkdir -p "$results/gate"
  awk -F '\t' '$4 != "NotExecuted" { print $1 }' "$results/test-times.tsv" | LC_ALL=C sort -u > "$results/gate/test-classes.txt"
  awk -F '\t' '$4 == "NotExecuted" { print $1 "\t" $2 }' "$results/test-times.tsv" | LC_ALL=C sort -u > "$results/gate/skipped-tests.txt"
  if [ -f tests/gate-test-classes.txt ] && [ -f tests/gate-skipped-tests.txt ]; then
    gate_classes_compared=1
    LC_ALL=C comm -23 <(LC_ALL=C sort -u tests/gate-test-classes.txt) "$results/gate/test-classes.txt" > "$results/gate/missing-classes.txt"
    LC_ALL=C comm -13 <(LC_ALL=C sort -u tests/gate-test-classes.txt) "$results/gate/test-classes.txt" > "$results/gate/new-classes.txt"
    LC_ALL=C comm -13 <(LC_ALL=C sort -u tests/gate-skipped-tests.txt) "$results/gate/skipped-tests.txt" > "$results/gate/newly-skipped.txt"
    LC_ALL=C comm -23 <(LC_ALL=C sort -u tests/gate-skipped-tests.txt) "$results/gate/skipped-tests.txt" > "$results/gate/no-longer-skipped.txt"
    if [ -s "$results/gate/missing-classes.txt" ] || [ -s "$results/gate/newly-skipped.txt" ]; then
      gate_status=3
      if [ "$status" -eq 0 ]; then status=3; fi
    fi
  fi
fi
# On a ticket branch: the test classes that ran, one per line.
if [ "$scope_mode" != "full" ]; then
  cut -f1 "$results/test-times.tsv" | sort -u > "$results/partial-run.txt"
fi

# Why the WPT runs were left out, for both WPT sections of report.md.
wpt_narrow_dirs=("${wpt_narrow_left_out[@]/Acid2/}")
if [ "$full_run_without_wpt" -eq 1 ]; then
  wpt_left_out_note="Left out in a full run without \`--wpt-all\` (#1564): the WPT runs are conformance numbers that never fail the run, and the build, tests and render step take most of a review package's time$(if [ ${#wpt_full_left_out[@]} -gt 0 ]; then echo ". The changed paths touch \`$(echo ${wpt_full_left_out[*]})\`, which the ticket runs take"; fi). Every WPT test runs in the nightly workflow and with \`tests/run-autotest.sh --wpt-all\`."
elif [ -n "${wpt_narrow_dirs[*]// /}" ]; then
  wpt_left_out_note="Left out in this narrow run (\`HUAIBRIDGE_TEST_NARROW=1\`, #1433), although the changed paths touch \`$(echo ${wpt_narrow_dirs[*]})\`: the WPT runs are numbers that never fail the run. Every WPT test runs in the nightly workflow and with \`tests/run-autotest.sh --wpt-all\`."
else
  wpt_left_out_note="Left out in this run: no changed path touches the WPT data or the WPT runner (see \"Scope\"). Every WPT test runs in the nightly workflow and with \`tests/run-autotest.sh --wpt-all\`."
fi
# The section "Rückschritte" of report.md with --gate (#1501): every runner's gate in one place, the newly passed tests as a
# hint to update the baselines, and the test classes against the last green nightly run. tests/bisect-regression.sh adds
# the commit that caused them at the end of report.md (the nightly workflow).
gate_lines() { if [ -f "$1" ]; then grep -c . "$1"; else echo 0; fi; }
gate_report_section() {
  local row label folder runner_status count newly gate total_regressions=0 total_newly=0
  local missing_count newly_skipped_count new_classes_count no_longer_skipped_count
  local gate_rows=("html5lib|html5lib|$html5lib_status" "WPT reftests|wpt|$wpt_status"
    "WPT testharness|wpt-testharness|$testharness_status" "WPT testharness (own engine)|wpt-testharness-il|$testharness_il_status"
    "WebAssembly spec|wasm-spec|$wasmspec_status" "test262|test262|$test262_status"
    "test262 syntax (own parser)|test262-parser|$test262_parser_status" "test262 (own engine)|test262-il|$test262_il_status"
    "test262 intl402 (own engine)|test262-intl402|$test262_intl402_status" "Acid1|acid1|$acid1_status" "Acid2|acid2|$acid2_status"
    "Acid3|acid3|$acid3_status"
    "Speedometer 3|speedometer|$speedometer_status")
  echo "## Rückschritte"
  echo
  echo "Each suite against the list of the tests that passed in its baseline (\`--gate\`): a test of the list that now fails, is skipped or does not run is a regression and makes the run fail (exit code 3)."
  echo
  echo "| Suite | Regressions | Newly passed | Gate |"
  echo "|---|---:|---:|---|"
  for row in "${gate_rows[@]}"; do
    IFS='|' read -r label folder runner_status <<< "$row"
    [ -d "$results/$folder" ] || continue
    count=$(gate_lines "$results/$folder/regressions.txt")
    newly=$(gate_lines "$results/$folder/newly-passed.txt")
    total_regressions=$((total_regressions + count))
    total_newly=$((total_newly + newly))
    case "$runner_status" in
      0) if [ "$folder" = wpt-testharness ] && [ "$testharness_list_written" -eq 1 ] && [ ! -f "$results/$folder/regressions.txt" ]; then
           gate="not gated: no list of the passed tests yet, this run wrote it (\`wpt-testharness/baseline-testharness-all-passed.txt\`), check it in"
         elif [ "$folder" = wpt-testharness ] && [ "$testharness_list_written" -eq 1 ]; then
           gate="passed; this run wrote the list of all pages (\`wpt-testharness/baseline-testharness-all-passed.txt\`), check it in when it changed"
         else
           gate=passed
         fi ;;
      3) if [ -f "$results/$folder/regressions.txt" ]; then gate="**failed**"; else gate="**failed** (no list of the passed tests, see its section)"; fi ;;
      *) gate="did not run (exit code $runner_status, see \`$folder.log\`)" ;;
    esac
    echo "| $label | $count | $newly | $gate |"
  done
  echo
  for row in "${gate_rows[@]}"; do
    IFS='|' read -r label folder runner_status <<< "$row"
    [ -s "$results/$folder/regressions.txt" ] || continue
    count=$(gate_lines "$results/$folder/regressions.txt")
    echo "### $label: $count regressions (\`$folder/regressions.txt\`)"
    echo
    head -n 20 "$results/$folder/regressions.txt" | sed 's/\t/ › /g; s/^/- `/; s/$/`/'
    if [ "$count" -gt 20 ]; then echo "- and $((count - 20)) more in \`$folder/regressions.txt\`"; fi
    echo
  done
  echo "### Test classes"
  echo
  if [ "$gate_classes_compared" -eq 1 ]; then
    missing_count=$(gate_lines "$results/gate/missing-classes.txt")
    newly_skipped_count=$(gate_lines "$results/gate/newly-skipped.txt")
    new_classes_count=$(gate_lines "$results/gate/new-classes.txt")
    no_longer_skipped_count=$(gate_lines "$results/gate/no-longer-skipped.txt")
    echo "Against \`tests/gate-test-classes.txt\` and \`tests/gate-skipped-tests.txt\`: listed test classes that did not run: **$missing_count** (\`gate/missing-classes.txt\`); skipped tests that are not listed: **$newly_skipped_count** (\`gate/newly-skipped.txt\`). Both are regressions; a ticket that does that on purpose edits the lists."
    if [ "$missing_count" -gt 0 ]; then echo; head -n 20 "$results/gate/missing-classes.txt" | sed 's/^/- missing: `/; s/$/`/'; fi
    if [ "$newly_skipped_count" -gt 0 ]; then echo; head -n 20 "$results/gate/newly-skipped.txt" | sed 's/\t/ › /; s/^/- newly skipped: `/; s/$/`/'; fi
    if [ "$new_classes_count" -gt 0 ] || [ "$no_longer_skipped_count" -gt 0 ]; then
      echo
      echo "Not on the lists yet: $new_classes_count test classes that ran (\`gate/new-classes.txt\`) and $no_longer_skipped_count listed skipped tests that are not skipped now (\`gate/no-longer-skipped.txt\`); take them over into the lists, so the gate guards them too."
    fi
  else
    echo "Not compared: \`tests/gate-test-classes.txt\` and \`tests/gate-skipped-tests.txt\` are not checked in yet. This run wrote them as \`gate/test-classes.txt\` and \`gate/skipped-tests.txt\`; check them in under those names."
  fi
  echo
  if [ "$total_newly" -gt 0 ]; then
    echo "**$total_newly tests pass now that are not on their baseline's list** (\`<suite>/newly-passed.txt\`): update the baselines and their lists with \`--update-baseline\` (CLAUDE.md, \"Per-test baselines and the gate\") in a ticket, so the gate guards them too."
    echo
  fi
  if [ "$gate_status" -ne 0 ]; then
    echo "The commit that caused the regressions: \`tests/bisect-regression.sh\` between the last green nightly run and this commit (the nightly workflow), in the section \"Rückschritte: Bisect\" at the end of this report."
  else
    echo "No regression."
  fi
}
# The section "Nightly checks" of report.md (#1502): the verdict of each check with its reason, whether a failure makes the run
# fail, the history of the last nights, then the details of each check (the acceptance table without the per-site screenshots,
# which are in acceptance/report.md; the soak report with its memory curve).
nightly_checks_section() {
  local row label check_status reason mark
  echo "## Nightly checks"
  echo
  echo "Acceptance criteria of release 1 that run every night, each with a status of its own: **C** the acceptance check of real sites (#1490), **B** the short soak run (#1465). A site that did not load in both browsers because of the network is **not measurable**, no failure. $(if [ "$checks_fail_run" -eq 1 ]; then echo "A failed check makes this run fail (exit code 4, \`--checks-fail-run\`)."; else echo "A failed check does not change the result above or the exit code (exit code 3 stays the gate's); \`--checks-fail-run\` makes it exit with 4."; fi)"
  echo
  echo "| Check | Status | Reason |"
  echo "|---|---|---|"
  for row in "${checks[@]}"; do
    IFS='|' read -r label check_status reason <<< "$row"
    mark=$check_status
    case "$check_status" in passed | "not measurable") ;; *) mark="**$check_status**" ;; esac
    echo "| $label | $mark | ${reason//|/\\|} |"
  done
  echo
  if [ -s "$results/nightly-checks.tsv" ]; then
    echo "### History"
    echo
    echo "The last nights, newest first (\`nightly-checks.tsv\`)."
    echo
    echo "| Date | Commit | Check | Status | Reason |"
    echo "|---|---|---|---|---|"
    # 14 nights: as many rows per night as this run has checks.
    tac "$results/nightly-checks.tsv" | head -n $((14 * ${#checks[@]})) | awk -F '\t' '{ gsub(/\|/, "\\|", $5); printf "| %s | %s | %s | %s | %s |\n", $1, $2, $3, $4, $5 }'
    echo
  fi
  if [ "$acceptance_status" != skipped ] && [ -f "$results/acceptance/report.md" ]; then
    echo "### Acceptance of real sites"
    echo
    echo "Its screenshots of every state in both browsers: \`acceptance/report.md\` and \`acceptance/<site>/\`; every number: \`acceptance/results.json\`."
    echo
    awk '/^## / { exit } !/^# / { print }' "$results/acceptance/report.md" | sed 's#](\#\([^)]*\))#](acceptance/report.md\#\1)#g'
    echo
  fi
  if [ "$soak_status" != skipped ] && [ -f "$results/soak/report.md" ]; then
    echo "### Soak run"
    echo
    sed -e '/^# /d' -e 's/^## /#### /' -e 's#(memory.svg)#(soak/memory.svg)#' -e 's#`samples.csv`#`soak/samples.csv`#' -e 's#`events.csv`#`soak/events.csv`#' "$results/soak/report.md"
    echo
  fi
  if [ "$acceptance_il_status" != skipped ] && [ -f "$results/acceptance-il/report.md" ]; then
    echo "### Acceptance of real sites (Script.IL)"
    echo
    echo "Informational (#1583), never a failure of the run. Its screenshots: \`acceptance-il/report.md\` and \`acceptance-il/<site>/\`; every number: \`acceptance-il/results.json\`."
    echo
    awk '/^## / { exit } !/^# / { print }' "$results/acceptance-il/report.md" | sed 's#](\#\([^)]*\))#](acceptance-il/report.md\#\1)#g'
    echo
  fi
  if [ "$soak_il_status" != skipped ] && [ -f "$results/soak-il/report.md" ]; then
    echo "### Soak run (Script.IL)"
    echo
    echo "Informational (#1583), never a failure of the run."
    echo
    sed -e '/^# /d' -e 's/^## /#### /' -e 's#(memory.svg)#(soak-il/memory.svg)#' -e 's#`samples.csv`#`soak-il/samples.csv`#' -e 's#`events.csv`#`soak-il/events.csv`#' "$results/soak-il/report.md"
    echo
  fi
}
# The section "Jint and Script.IL" of report.md (#1583, --both-engines): the headline of every check that ran on both engines
# next to each other (the summary line its program prints, the soak run's verdict), then Speedometer per step both finished
# and every WPT testharness.js directory with the subtests each engine passed.
engine_line() {
  local log=$1 prefix=$2 line
  line=$( [ -f "$log" ] && grep -a "^$prefix" "$log" | tail -n 1)
  if [ -n "$line" ]; then echo "${line#*: }" | sed 's/|/\\|/g'; else echo "did not run (see \`$(basename "$log")\`)"; fi
}
engine_verdict() {
  local folder=$1 verdict_status verdict_reason
  if [ -f "$results/$folder/verdict.txt" ]; then
    IFS=$'\t' read -r verdict_status verdict_reason < "$results/$folder/verdict.txt"
    echo "$verdict_status: ${verdict_reason//|/\\|}"
  else
    echo "did not run (see \`$folder.log\`)"
  fi
}
wpt_total() {
  if [ -f "$1" ]; then awk -F '|' '/^\| \*\*Total\*\* / { gsub(/ /, "", $4); gsub(/ /, "", $5); gsub(/ /, "", $6); print $4 " of " $5 " subtests (" $6 " %)" }' "$1"; else echo "did not run"; fi
}
engines_section() {
  echo "## Jint and Script.IL"
  echo
  echo "The checks that ran on both script engines (\`--both-engines\`, #1583): Jint, the default, and the own engine Script.IL (\`--engine il\`), the evidence #1498 asks for before the switch. Each run's own section follows below (the Script.IL ones with \"(Script.IL)\" in their heading); the checks on Script.IL never fail the run."
  echo
  echo "| Check | Jint | Script.IL |"
  echo "|---|---|---|"
  if [ "$real_sites_il_status" != skipped ]; then
    echo "| Real sites | $(engine_line "$results/real-sites.log" "Real sites (Jint): ") | $(engine_line "$results/real-sites-il.log" "Real sites (Script.IL): ") |"
  fi
  if [ "$bot_checks_il_status" != skipped ]; then
    echo "| Bot checks | $(engine_line "$results/bot-checks.log" "Real sites (Jint): ") | $(engine_line "$results/bot-checks-il.log" "Real sites (Script.IL): ") |"
  fi
  if [ "$acceptance_il_status" != skipped ]; then
    echo "| Acceptance of real sites (C) | $(engine_line "$results/acceptance.log" "Acceptance (Jint): ") | $(engine_line "$results/acceptance-il.log" "Acceptance (Script.IL): ") |"
  fi
  if [ "$soak_il_status" != skipped ]; then
    echo "| Soak run (B) | $(engine_verdict soak) | $(engine_verdict soak-il) |"
  fi
  if [ "$speedometer_il_status" != skipped ]; then
    echo "| Speedometer 3 | $(engine_line "$results/speedometer.log" "Speedometer 3: ManagedWebEngine ") | $(engine_line "$results/speedometer-il.log" "Speedometer 3: ManagedWebEngine (Script.IL) ") |"
  fi
  if [ "$testharness_all_il_status" != skipped ]; then
    echo "| WPT testharness, every page | $(wpt_total "$results/wpt-testharness/per-dir.md") | $(wpt_total "$results/wpt-testharness-all-il/per-dir.md") |"
  fi
  echo
  if [ "$speedometer_il_status" != skipped ]; then
    if [ -f "$results/speedometer/engines.md" ]; then
      sed 's/^## /### /' "$results/speedometer/engines.md"
    else
      echo "### Speedometer 3: Jint and Script.IL"
      echo
      echo "The comparison per step did not run. See \`speedometer-il.log\`."
    fi
    echo
  fi
  if [ "$testharness_all_il_status" != skipped ]; then
    echo "### WPT testharness.js pages per directory"
    echo
    echo "Every vendored testharness.js page on both engines: the subtests passed of those the page reported (a page that stops early reports fewer). Per page: \`wpt-testharness/results.tsv\` and \`wpt-testharness-all-il/results.tsv\`."
    echo
    if [ -f "$results/wpt-testharness/per-dir.md" ] && [ -f "$results/wpt-testharness-all-il/per-dir.md" ]; then
      echo "| Directory | Pages | Jint passed | of | % | Script.IL passed | of | % |"
      echo "|---|---:|---:|---:|---:|---:|---:|---:|"
      awk -F '|' '
        function trim(text) { gsub(/^ +| +$/, "", text); return text }
        FNR <= 2 || NF < 6 { next }
        { dir = trim($2) }
        FILENAME == ARGV[1] { if (!(dir in pages)) order[++n] = dir; pages[dir] = trim($3); jint[dir] = trim($4) " | " trim($5) " | " trim($6) }
        FILENAME == ARGV[2] { if (!(dir in pages)) { order[++n] = dir; pages[dir] = trim($3) } il[dir] = trim($4) " | " trim($5) " | " trim($6) }
        function row(d) { printf "| %s | %s | %s | %s |\n", d, pages[d], (d in jint) ? jint[d] : "- | - | -", (d in il) ? il[d] : "- | - | -" }
        END { for (i = 1; i <= n; i++) if (order[i] != "**Total**") row(order[i]); row("**Total**") }
      ' "$results/wpt-testharness/per-dir.md" "$results/wpt-testharness-all-il/per-dir.md"
    else
      echo "Not both runs wrote their table (exit codes $testharness_status and $testharness_all_il_status). See \`wpt-testharness.log\` and \`wpt-testharness-all-il.log\`."
    fi
    echo
  fi
}
report="$results/report.md"
{
  echo "# Automated tests"
  echo
  if [ "$status" -eq 0 ]; then echo "Result: **passed**"; else echo "Result: **failed** (exit code $status)"; fi
  if [ "$status" -eq 4 ]; then echo; echo "A nightly check failed (exit code 4, \`--checks-fail-run\`): see \"Nightly checks\"."; fi
  if [ "$compare_status" -eq 1 ]; then
    echo
    echo "The render comparison found changed pages (see \"Render comparison\")."
  elif [ "$compare_status" -ne 0 ]; then
    echo
    echo "The render comparison did not run (exit code $compare_status). See \`render-compare.log\`."
  fi
  if [ ${#checks[@]} -gt 0 ]; then echo; nightly_checks_section; fi
  if [ ${#gate_args[@]} -gt 0 ]; then echo; gate_report_section; fi
  if [ "$both_engines" -eq 1 ]; then echo; engines_section; fi
  echo
  echo "| Suite | Passed | Failed | Skipped |"
  echo "|---|---:|---:|---:|"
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
    # #1286: the error, the start of the stack trace and the output of each failed test, so the report alone says where
    # it failed (a test that waits in vain writes what it saw into its output).
    echo "### Errors and output of the failed tests"
    echo
    for trx in "${trx_files[@]}"; do
      awk -v RS='<' '
        function text() { return substr($0, index($0, ">") + 1) }
        function cap(value, lines, parts, n, i, out) {
          n = split(value, parts, "\n"); out = ""
          for (i = 1; i <= n && i <= lines; i++) out = out parts[i] "\n"
          if (n > lines) out = out "(" n - lines " more lines in dotnet-test.log)\n"
          return out
        }
        /^UnitTestResult / && / outcome="Failed"/ {
          failed = 1; output = ""; error = ""; stack = ""
          match($0, / testName="[^"]*"/); name = substr($0, RSTART + 11, RLENGTH - 12)
        }
        failed && /^TextMessages>/ { part = "output" }
        failed && /^ErrorInfo>/ { part = "error" }
        failed && /^Message>/ { if (part == "output") output = output text() "\n"; else if (part == "error") error = error text() "\n" }
        failed && /^StackTrace>/ { stack = text() "\n" }
        failed && /^\/UnitTestResult>/ {
          printf "`%s`:\n\n```text\n%s%s", name, cap(error, 30), cap(stack, 15)
          if (output != "") printf "Output:\n%s", cap(output, 120)
          printf "```\n\n"
          failed = 0; part = ""
        }
      ' "$trx"
    done | sed 's/&quot;/"/g; s/&apos;/'"'"'/g; s/&lt;/</g; s/&gt;/>/g; s/&#xD;//g; s/&#xA;/\n/g; s/&amp;/\&/g'
  fi
  if [ "$build_status" -eq 0 ] && [ ${#selected_tests[@]} -eq 0 ]; then
    echo "No test project ran: the changed paths of this partial run reach none (see \"Scope\")."
    echo
  elif [ ${#trx_files[@]} -eq 0 ]; then
    echo "No test results: the build or the test run failed before any test ran. See \`dotnet-test.log\`."
    echo
  fi
  echo "## Scope"
  echo
  case "$scope_mode" in
    full) echo "Full run ($scope_reason): every test project and every step; the WPT runs $(if [ "$wpt_all" -eq 1 ]; then echo "for every WPT test (\`--wpt-all\`)"; elif [ "$full_run_without_wpt" -eq 1 ]; then echo "left out (#1564: conformance numbers that never fail the run; changed paths from $changed_source: ${#changed_files[@]}; every WPT test runs nightly and with \`--wpt-all\`)"; else echo "only for the WPT directories the changed paths touch (a ticket run that became a full run)"; fi)." ;;
    ticket) echo "Partial run on a ticket branch (\`HUAIBRIDGE_TEST_SCOPE=ticket\`, $scope_reason): the test projects and steps the changed paths reach directly (\`tests/test-scope.sh\`, #1433; what they reach only through other projects runs in the review package's full run). The test classes that ran are listed in \`partial-run.txt\`." ;;
    narrow) echo "Narrow run on a ticket branch (\`HUAIBRIDGE_TEST_NARROW=1\`, $scope_reason): only the test projects and steps the changed paths reach directly (\`tests/test-scope.sh\`). The test classes that ran are listed in \`partial-run.txt\`." ;;
  esac
  if [ "$scope_mode" = "full" ]; then
    echo
    echo "WPT reftests and testharness.js pages: $(if [ "$full_run_without_wpt" -eq 1 ]; then echo "left out (#1564: only with \`--wpt-all\` in a full run)"; elif [ "$run_wpt" -eq 0 ]; then echo "left out (no changed path touches the WPT data or runner)"; elif [ ${#wpt_prefixes[@]} -gt 0 ]; then echo "only \`${wpt_prefixes[*]}\`"; else echo "every reftest and the default testharness.js pages"; fi)."
  else
    echo
    echo "Test projects: ${#selected_tests[@]} of ${#all_test_projects[@]}$(for project in "${selected_tests[@]}"; do printf ', `%s`' "$(basename "$project" .csproj)"; done)."
    echo "html5lib: $([ "$run_html5lib" -eq 1 ] && echo ran || echo left out); WPT reftests and testharness.js pages: $(if [ "$run_wpt" -eq 0 ]; then echo left out; elif [ ${#wpt_prefixes[@]} -gt 0 ]; then echo "only \`${wpt_prefixes[*]}\`"; else echo ran; fi); Acid1, Acid2 and Acid3: $([ "$run_acid2" -eq 1 ] && echo ran || echo left out); render step and comparison: $(if [ "$run_render" -eq 0 ]; then echo left out; elif [ ${#render_features[@]} -gt 0 ]; then echo "only \`${render_features[*]}\`"; else echo "every reference page"; fi)."
    if [ "$build_headless" -eq 0 ]; then
      echo "Not built in this run (#1318): \`ManagedWebEngine.Host.Headless\` (and the engine projects only it needs): no step that runs and no selected test project needs it."
    fi
    if [ ${#windows_builds_left_out[@]} -gt 0 ]; then
      echo "Not built in this run (#1282): $(for project in "${windows_builds_left_out[@]}"; do printf '`%s` ' "$(basename "$project" .csproj)"; done | sed 's/ $//; s/ /, /g'), the Windows-only WPF and WinForms projects, because no changed path lies in their own folders; the review package's full run builds them and the Windows CI job runs their tests."
    fi
  fi
  echo
  echo "## Where the time went"
  echo
  echo "Wall-clock time of each phase (the whole run: $((run_seconds / 60)):$(printf '%02d' $((run_seconds % 60))) min)."
  echo
  echo "| Phase | Seconds |"
  echo "|---|---:|"
  for phase in "${phases[@]}"; do echo "| ${phase%|*} | ${phase##*|} |"; done
  echo
  if [ ${#trx_files[@]} -gt 0 ]; then
    echo "### Test projects"
    echo
    echo "Wall-clock seconds of each test project (start to finish of its TRX file), slowest first; dotnet test runs as many projects side by side as the machine has cores."
    echo
    echo "| Test project | Seconds |"
    echo "|---|---:|"
    test_project_rows
    echo
  fi
  if [ -s "$results/test-times.tsv" ]; then
    echo "### Test classes"
    echo
    echo "Sum of the test times per class from the TRX files, slowest first (tests of a project run in parallel, so the sums can exceed the phase)."
    echo
    echo "| Test class | Tests | Seconds |"
    echo "|---|---:|---:|"
    awk -F '\t' '{ count[$1]++; sum[$1] += $3 } END { for (c in sum) printf "%.3f\t%s\t%d\n", sum[c], c, count[c] }' "$results/test-times.tsv" \
      | sort -g -r | awk -F '\t' '{ printf "| `%s` | %d | %.1f |\n", $2, $3, $1 }'
    echo
    echo "### Tests"
    echo
    echo "Every test with its time, slowest first (also in \`test-times.tsv\`)."
    echo
    echo "<details><summary>$(wc -l < "$results/test-times.tsv") tests</summary>"
    echo
    echo "| Test | Seconds | Outcome |"
    echo "|---|---:|---|"
    awk -F '\t' '{ gsub(/\|/, "\\|", $2); printf "| `%s` | %.2f | %s |\n", $2, $3, $4 }' "$results/test-times.tsv"
    echo
    echo "</details>"
    echo
  fi
  if { [ "$html5lib_status" = 0 ] || [ "$html5lib_status" = 3 ]; } && [ -f "$results/html5lib/report-section.md" ]; then
    cat "$results/html5lib/report-section.md"
  elif [ "$html5lib_status" = skipped ]; then
    echo "## html5lib"
    echo
    echo "Left out in this partial run: the changed paths do not reach it (see \"Scope\")."
  else
    echo "## html5lib"
    echo
    echo "The html5lib suite did not run (exit code $html5lib_status). See \`html5lib.log\`."
  fi
  echo
  if { [ "$wpt_status" = 0 ] || [ "$wpt_status" = 3 ]; } && [ -f "$results/wpt/report-section.md" ]; then
    cat "$results/wpt/report-section.md"
  elif [ "$wpt_status" = skipped ]; then
    echo "## WPT reftests"
    echo
    echo "$wpt_left_out_note"
  else
    echo "## WPT reftests"
    echo
    echo "The WPT reftests did not run (exit code $wpt_status). See \`wpt.log\`."
  fi
  echo
  if { [ "$testharness_status" = 0 ] || [ "$testharness_status" = 3 ]; } && [ -f "$results/wpt-testharness/report-section.md" ]; then
    cat "$results/wpt-testharness/report-section.md"
  elif [ "$testharness_status" = skipped ]; then
    echo "## WPT testharness"
    echo
    echo "$wpt_left_out_note"
  else
    echo "## WPT testharness"
    echo
    echo "The WPT testharness.js pages did not run (exit code $testharness_status). See \`wpt-testharness.log\`."
  fi
  echo
  if { [ "$testharness_il_status" = 0 ] || [ "$testharness_il_status" = 3 ]; } && [ -f "$results/wpt-testharness-il/report-section.md" ]; then
    cat "$results/wpt-testharness-il/report-section.md"
    echo
  elif [ "$testharness_il_status" != skipped ]; then
    echo "## WPT testharness (own engine)"
    echo
    echo "The WPT testharness.js pages on the own engine did not run (exit code $testharness_il_status). See \`wpt-testharness-il.log\`."
    echo
  fi
  if compgen -G "$results/reports/blazor-*.md" > /dev/null; then
    echo "## Blazor WebAssembly"
    echo
    echo "The Blazor WebAssembly template app (\`tests/fixtures/BlazorSample\`, BlazorTests; on the own JavaScript engine, Script.IL, by OwnEngineBlazorTests, #1571; published with AOT compilation by AotBlazorTests, #1313): the size of the runtime's module \`dotnet.native.<hash>.wasm\` and the seconds from the navigation to the rendered Home page and to an interactive Counter (its first click counted), on this machine."
    echo
    echo "| Build | Engine | Module | Home rendered | Counter interactive |"
    echo "|---|---|---|---|---|"
    cat "$results/reports"/blazor-*.md
    echo
  fi
  if { [ "$wasmspec_status" -eq 0 ] || [ "$wasmspec_status" -eq 3 ]; } && [ -f "$results/wasm-spec/report-section.md" ]; then
    cat "$results/wasm-spec/report-section.md"
  else
    echo "## WebAssembly spec tests"
    echo
    echo "The WebAssembly spec tests did not run (exit code $wasmspec_status). See \`wasm-spec.log\`."
  fi
  echo
  if [ "$run_test262" -eq 1 ]; then
    if { [ "$test262_status" -eq 0 ] || [ "$test262_status" -eq 3 ]; } && [ -f "$results/test262/report-section.md" ]; then
      cat "$results/test262/report-section.md"
    else
      echo "## test262"
      echo
      echo "The test262 suite did not run (exit code $test262_status). See \`test262.log\`."
    fi
    echo
    if { [ "$test262_parser_status" -eq 0 ] || [ "$test262_parser_status" -eq 3 ]; } && [ -f "$results/test262-parser/report-section.md" ]; then
      cat "$results/test262-parser/report-section.md"
    else
      echo "## test262 syntax (own parser)"
      echo
      echo "The parse-only run of the own parser did not run (exit code $test262_parser_status). See \`test262-parser.log\`."
    fi
    echo
    if { [ "$test262_il_status" -eq 0 ] || [ "$test262_il_status" -eq 3 ]; } && [ -f "$results/test262-il/report-section.md" ]; then
      cat "$results/test262-il/report-section.md"
    else
      echo "## test262 (own engine)"
      echo
      echo "The test262 run against the own engine did not run (exit code $test262_il_status). See \`test262-il.log\`."
    fi
    echo
    if { [ "$test262_intl402_status" -eq 0 ] || [ "$test262_intl402_status" -eq 3 ]; } && [ -f "$results/test262-intl402/report-section.md" ]; then
      cat "$results/test262-intl402/report-section.md"
    else
      echo "## test262 intl402 (own engine)"
      echo
      echo "The intl402 run against the own engine did not run (exit code $test262_intl402_status). See \`test262-intl402.log\`."
    fi
    echo
  fi
  if [ "$run_speedometer" -eq 1 ]; then
    if { [ "$speedometer_status" -eq 0 ] || [ "$speedometer_status" -eq 3 ]; } && [ -f "$results/speedometer/summary.md" ]; then
      cat "$results/speedometer/summary.md"
    else
      echo "## Speedometer 3"
      echo
      echo "Speedometer did not run (exit code $speedometer_status). See \`speedometer.log\`."
    fi
    echo
  fi
  if [ "$speedometer_il_status" != skipped ]; then
    if { [ "$speedometer_il_status" -eq 0 ] || [ "$speedometer_il_status" -eq 3 ]; } && [ -f "$results/speedometer-il/summary.md" ]; then
      sed 's#`speedometer/results.json`#`speedometer-il/results.json`#' "$results/speedometer-il/summary.md"
    else
      echo "## Speedometer 3 (Script.IL)"
      echo
      echo "Speedometer on the own engine did not run (exit code $speedometer_il_status). See \`speedometer-il.log\`."
    fi
    echo
  fi
  if [ "$run_real_sites" -eq 1 ]; then
    if [ "$real_sites_status" -eq 0 ] && [ -f "$results/real-sites/report-section.md" ]; then
      cat "$results/real-sites/report-section.md"
    else
      echo "## Real sites"
      echo
      echo "The real-site check did not run (exit code $real_sites_status). See \`real-sites.log\`."
    fi
    echo
  fi
  # The runs on Script.IL (#1583) and the bot checks: their summaries link one folder up, into their own results folder.
  for row in "real-sites-il|$real_sites_il_status|Real sites (Script.IL)|Real sites (Script.IL)" \
    "bot-checks|$bot_checks_status|Real sites|Bot checks" "bot-checks-il|$bot_checks_il_status|Real sites (Script.IL)|Bot checks (Script.IL)"; do
    IFS='|' read -r folder run_status heading label <<< "$row"
    [ "$run_status" = skipped ] && continue
    if [ "$run_status" -eq 0 ] && [ -f "$results/$folder/report-section.md" ]; then
      sed "1s/^## $heading\$/## $label/" "$results/$folder/report-section.md"
    else
      echo "## $label"
      echo
      echo "$label did not run (exit code $run_status). See \`$folder.log\`."
    fi
    echo
  done
  for acid_row in "Acid1|acid1|$acid1_status" "Acid2|acid2|$acid2_status"; do
    IFS='|' read -r acid_name acid_folder acid_status <<< "$acid_row"
    if { [ "$acid_status" = 0 ] || [ "$acid_status" = 3 ]; } && [ -f "$results/$acid_folder/report-section.md" ]; then
      cat "$results/$acid_folder/report-section.md"
    elif [ "$acid_status" = skipped ]; then
      echo "## $acid_name"
      echo
      # The narrow run names both Acid steps "Acid2" in wpt_narrow_left_out (tests/test-scope.sh).
      if [[ " ${wpt_narrow_left_out[*]} " == *" Acid2 "* ]]; then
        echo "Left out in this narrow run (#1433), although the changed paths reach it: it runs in the review package's full run."
      else
        echo "Left out in this partial run: the changed paths do not reach it (see \"Scope\")."
      fi
    else
      echo "## $acid_name"
      echo
      echo "$acid_name did not run (exit code $acid_status). See \`$acid_folder.log\`."
    fi
    echo
  done
  if { [ "$acid3_status" = 0 ] || [ "$acid3_status" = 3 ]; } && [ -f "$results/acid3/report-section.md" ]; then
    cat "$results/acid3/report-section.md"
  elif [ "$acid3_status" = skipped ]; then
    echo "## Acid3"
    echo
    if [[ " ${wpt_narrow_left_out[*]} " == *" Acid2 "* ]]; then
      echo "Left out in this narrow run (#1433), although the changed paths reach it: it runs in the review package's full run."
    else
      echo "Left out in this partial run: the changed paths do not reach it (see \"Scope\")."
    fi
  else
    echo "## Acid3"
    echo
    echo "Acid3 did not run (exit code $acid3_status). See \`acid3.log\`."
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
  # The WebAssembly spec assertions that contradict core 3.0 (#1599), which the runner leaves out of its counts.
  if [ -f "$results/wasm-spec/left-out.md" ]; then
    cat "$results/wasm-spec/left-out.md"
  fi
  # Tests that skip for a reason of this machine write it as a line into the reports (left-out-*.md), e.g. the renderer
  # sandbox's Landlock test (#1462) on a kernel without Landlock.
  if compgen -G "$results/reports/left-out-*.md" > /dev/null; then
    cat "$results/reports"/left-out-*.md
  fi
  if [ -n "$gstreamer_missing" ]; then
    echo "Left out by name: \`GStreamerMediaBackendContractTests\` (the media backend contract against the GStreamer backend: a clip generated with \`videotestsrc\` opens, plays, seeks and ends with red frames probed, and a clip whose codec no plugin decodes reports the missing plugin with its installation page): $gstreamer_missing. The unit tests of the bus message mapping and the installation pages run, the contract runs against the test backend, and the missing-plugin hint is shown from a simulated error (\`screenshots/media/missing-plugin.png\`)."
  fi
  if [ -n "$capture_missing" ]; then
    echo "Left out by name: \`GStreamerCaptureBackendContractTests\` (#1505: the capture contract against the GStreamer backend's test device, \`videotestsrc\` and \`audiotestsrc\`: the device list, frames of the wanted size and frame rate, PCM of the wanted rate, stop, and an unplugged device that ends with an error): $capture_missing. The device list over a faked monitor (\`CaptureDeviceListTests\`) and the same contract through the media process's wire against a fake backend (\`FakeCaptureBackendThroughProcessContractTests\`) run."
  fi
  if [ -n "$wasm_tools_missing" ] && [[ " ${selected_tests[*]} " == *"ManagedWebEngine.Host.Headless.Tests.csproj"* ]]; then
    echo "Left out by name: \`AotBlazorTests\` and \`OutOfProcessAotBlazorTests\` (#1313: the Blazor template app published with AOT compilation, \`-p:RunAOTCompilation=true\`, with the checks of BlazorTests in process and out of process): the \`wasm-tools\` workload is not installed on this machine (\`dotnet workload list\`), and the AOT publish needs it (with Emscripten). It is not in the NuGet cache and installing it needs network; the agent container's .NET SDK is read-only, so it cannot be installed there. The Linux job of \`ci/github-actions/ci.yml\` installs it and runs them. The interpreted Blazor tests run."
  fi
  if [[ " ${selected_tests[*]} " == *" $wpf_tests "* ]]; then
    echo "Left out by name: the project \`ManagedWebEngine.Host.Wpf.Tests\` (the WPF web view and sample window: control logic, input mapping with the IME, automation peers, the screenshot \`screenshots/wpf/start-page.png\`): WPF needs Windows. It is built here (\`EnableWindowsTargeting\`) but its tests run only in the Windows job of \`ci/github-actions/ci.yml\`."
  fi
  for project in "${windows_tests_built[@]}"; do
    case "$project" in
      *ManagedWebEngine.Host.WinForms.Tests.csproj)
        echo "Left out by name: \`ManagedWebEngine.Host.WinForms.Tests\` (the WinForms web view and its sample window, #1264: input and IME mapping, the crash page, the accessible objects, the screenshot \`screenshots/winforms/start-page.png\`): WinForms needs the Windows desktop runtime. The control, the sample and the tests are built here (\`EnableWindowsTargeting\`); the tests run in the Windows job of \`ci/github-actions/ci.yml\`." ;;
      *ManagedWebEngine.Host.Wpf.DevTools.Tests.csproj)
        echo "Left out by name: \`ManagedWebEngine.Host.Wpf.DevTools.Tests\` (the WPF inspector \`DevToolsView\` and its F12 dock in the WPF sample window, #1265: the Elements, Console, Network and Sources tabs against the scripted connection, the screenshots \`screenshots/wpf/inspector.png\`, \`inspector-console.png\`, \`inspector-network.png\` and \`inspector-sources.png\`): WPF needs Windows. The control, the sample and the tests are built here (\`EnableWindowsTargeting\`); the tests run in the Windows job of \`ci/github-actions/ci.yml\`." ;;
      *ManagedWebEngine.Host.WinForms.DevTools.Tests.csproj)
        echo "Left out by name: \`ManagedWebEngine.Host.WinForms.DevTools.Tests\` (the WinForms inspector \`DevToolsView\`, #1266: the Elements, Console, Network and Sources tabs in the scenarios of the Avalonia inspector's tests and the Performance and Memory tabs, #1329, the screenshots \`screenshots/winforms/inspector-elements.png\`, \`inspector-console.png\`, \`inspector-network.png\`, \`inspector-sources.png\`, \`inspector-performance.png\` and \`inspector-memory.png\`): WinForms needs the Windows desktop runtime. The inspector and its tests are built here (\`EnableWindowsTargeting\`); the tests run in the Windows job of \`ci/github-actions/ci.yml\`." ;;
    esac
  done
  echo "Left out by name: \`MediaFoundationBackendContractTests\` (Contracts.Tests): the Media Foundation media backend needs Windows (Media Foundation, Direct3D 11, the H.264 sink writer of its test video); it runs in the Windows job of \`ci/github-actions/ci.yml\`."
  if [ "$build_headless" -eq 0 ]; then
    echo "WebGPU probe not needed in this partial run: no step that runs and no selected test project needs the headless host or the WebGPU backend, so the headless host was not built and \`tests/webgpu-probe.sh\` did not run (see \"Scope\"). Nothing is said here about the WebGPU adapter of this machine."
  elif [ -n "$webgpu_adapter" ]; then
    echo "WebGPU: the GPU contract tests and the \`webgpu\` reference pages ran on the adapter \`$webgpu_adapter\`, found through $webgpu_driver."
  else
    echo "Left out by name: \`ManagedWebEngine.Contracts.Tests.Gpu.WgpuGpuContract\` and \`ManagedWebEngine.Contracts.Tests.Gpu.IpcWgpuGpuContract\` (the WebGPU contract tests against wgpu, directly and through the GPU process's proxies): the engine finds no WebGPU adapter on this machine (no Vulkan or GL driver that wgpu can use, and no SwiftShader of Playwright's Chromium). The WebGPU binding tests (\`GpuTests\`, over a test double) and \`WgpuGpuWithoutAdapterTests\` run, and the \`webgpu\` reference pages are compared with their no-adapter references (\`<page>.no-adapter.png\`)."
  fi
  # WebGL's integration tests (#1220) need Mesa's EGL and GLES (llvmpipe); without them they are skipped.
  if ! ldconfig -p 2> /dev/null | grep -q 'libEGL.so.1' || ! ldconfig -p 2> /dev/null | grep -q 'libGLESv2.so.2'; then
    echo "Left out by name: \`WebGlIntegrationTests\` (skipped: clear, triangle, textured quad, depth test, read back pixels) and \`WebGl2IntegrationTests\` (skipped: VAO draw, uniform buffer, instanced draw, multiple render targets, 3D texture sample, transform feedback capture): this machine has no Mesa EGL and GLES (\`libEGL.so.1\`, \`libGLESv2.so.2\`; the agent container's image does not bring them), so WebGL is off and \`getContext('webgl')\` and \`getContext('webgl2')\` return null, also on the \`webgl\` and \`webgl2\` reference pages. The validation layer's unit tests run against a fake GL. The integration tests run in the Linux CI job (Mesa installed) and on ANGLE in the Windows CI job."
  fi
  echo "The test browser's client page (\`src/Hosts/ManagedWebEngine.Host.Web/wwwroot\`) is not screenshot-tested: the agent container has no browser. Its server is tested over the WebSocket, and the frames it sends go to \`screenshots/web-host/\`."
  echo "Of the conformance suites html5lib tree-construction, the WebAssembly spec tests, Acid1, Acid2 and Acid3 run here, the WPT reftests (with and without scripts) and testharness.js pages on a ticket branch only for the WPT directories the changed paths touch and in a full run only with \`--wpt-all\` (#1564; all reftests and the \`dom/events\` pages with \`--wpt-all\`, nightly); test262 runs only with \`--test262\` and every WPT testharness.js page only with \`--wpt-testharness-all\` (both nightly) (Acid3 since #1603)."
  echo
  echo "## Rendered reference pages"
  echo
  if [ "$run_render" -eq 0 ]; then
    echo "Left out in this partial run: the changed paths do not reach the render step (see \"Scope\")."
  elif [ "$render_ran" -eq 0 ]; then
    echo "The render step did not run: the headless host was not built (see \`build.log\`)."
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
    if [ ${#render_features[@]} -gt 0 ]; then
      echo "This partial run rendered and compared only the feature folders \`${render_features[*]}\`; the other reference pages were left out on purpose (see \"Scope\")."
      echo
    fi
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
    echo "Phase durations of each rendered page in ms, from the host's \`--timings\` (one cold process per page, as many at once as the machine has cores, so the numbers include warm-up)."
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
