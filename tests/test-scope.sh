# Sourced by tests/run-autotest.sh from the repository root. Decides which part of the suite runs.
# - Without HUAIBRIDGE_TEST_SCOPE=ticket (review packages, CI, nightly, a local run) every test project, html5lib,
#   Acid2 and the render step with its comparison of every reference page run; the WPT runs (reftests and testharness.js
#   pages) only with tests/run-autotest.sh --wpt-all (#1564; the nightly workflow, and a ticket that moves a WPT pass
#   count), which runs every WPT test. On a ticket branch the WPT steps take the WPT directories the changed paths touch
#   and share a time budget (tests/run-autotest.sh, #1433: 60 s); report.md names the pages they did not reach.
# - With HUAIBRIDGE_TEST_SCOPE=ticket and HUAIBRIDGE_CHANGED_FILES (a file with one changed path per line) only the parts
#   the changed paths reach directly run (#1433): a test project runs when a changed path lies in its own folder, in the
#   folder of a project it references itself (not through other projects: those run in the review package's full run,
#   so a ticket run stays within 10 minutes) or is a file they link in from elsewhere (<Compile Include="..\...">), or is
#   a file its tests read at run time (scope_data_rules below: the reference pages, the WebAssembly spec suite, the
#   test262 harness, THIRD-PARTY-NOTICES.md, the src project files). The html5lib suite runs when its runner, a project
#   it references itself or its data change, the WPT runs (reftests, testharness.js pages) only for the
#   WPT directories that hold a changed path, and for the default subset dom/events/ when the WPT runner's code or the
#   shared WPT folders change; Acid2 only when the WPT runner's code or the Acid data change (they never fail the run,
#   and all WPT reftests alone take longer than a ticket run may; a changed baseline file runs nothing), and the render
#   step with its comparison only for the feature folders of changed reference pages (#1282; every page when the
#   comparison runner changes; the review package's full run renders every page). A change to a build-wide file
#   (Directory.Build.props, Directory.Packages.props, global.json, tests/Directory.Build.props) runs everything but the
#   WPT runs, which stay by directory; the solution file only lists the projects, whose own folders select them.
#   Documentation, CI files and the test scripts map to no test project. The Windows-only WPF and WinForms test
#   projects (built here, run in the Windows CI job) build only when their own folders change (#1282, also narrow).
# - With HUAIBRIDGE_TEST_NARROW=1 as well (the rerun after a ticket run timed out) the same test projects run, the
#   render step only for changed reference pages, html5lib only when its own runner or data change, no
#   WPT run and no Acid2 (#1433: numbers that never fail the run; the review package's full run takes Acid2, the WPT
#   runs run nightly and with --wpt-all); build-wide files map to nothing.
# Sets: scope_mode (full, ticket or narrow), scope_reason, changed_source, selected_tests (the test projects' .csproj
# paths), run_html5lib, run_wpt (WPT reftests and testharness.js pages), run_acid2 (the Acid1 and Acid2 steps together, #1602), run_render (0 or 1), wpt_prefixes
# (the WPT directories the WPT runs take, e.g. css/css-masking/; empty with run_wpt=1 only after --wpt-all: every
# reftest and the default testharness pages), render_features (empty: every feature folder) and build_headless (0 or 1:
# whether the headless host is built and the WebGPU probe runs, at the end of this file), wpt_narrow_left_out (the WPT
# directories and Acid2 a narrow run leaves out), full_run_without_wpt (1 in a full run that is no ticket run, which
# takes no WPT step without --wpt-all, #1564) and wpt_full_left_out (the WPT directories such a run leaves out).

scope_mode=full
scope_reason="full run"
selected_tests=()
run_html5lib=1
run_wpt=1
run_acid2=1
run_render=1
wpt_prefixes=()
render_features=()

all_test_projects=()
for csproj in tests/*/*.csproj; do
  grep -q '<IsTestProject>false</IsTestProject>' "$csproj" || all_test_projects+=("$csproj")
done

# The changed paths: HUAIBRIDGE_CHANGED_FILES when given (ticket branches; also used by a full run that gets it),
# otherwise the paths changed since the branch left origin/main (empty on main itself or without origin/main): a full
# run only names the WPT directories among them that it leaves out (#1564). changed_source names where they came from,
# for report.md.
changed_files=()
changed_source="none"
if [ -n "${HUAIBRIDGE_CHANGED_FILES:-}" ] && [ -r "$HUAIBRIDGE_CHANGED_FILES" ]; then
  while IFS= read -r line; do
    line=${line%$'\r'}
    [ -n "$line" ] && changed_files+=("$line")
  done < "$HUAIBRIDGE_CHANGED_FILES"
  changed_source="HUAIBRIDGE_CHANGED_FILES"
fi
if [ "${HUAIBRIDGE_TEST_SCOPE:-}" = "ticket" ]; then
  if [ "$changed_source" = "HUAIBRIDGE_CHANGED_FILES" ]; then
    if [ "${HUAIBRIDGE_TEST_NARROW:-}" = "1" ]; then scope_mode=narrow; else scope_mode=ticket; fi
  else
    scope_reason="HUAIBRIDGE_TEST_SCOPE=ticket without a readable HUAIBRIDGE_CHANGED_FILES: full run"
  fi
fi
if [ "$changed_source" = "none" ] && git rev-parse --verify -q origin/main > /dev/null 2>&1; then
  mapfile -t changed_files < <(git diff --name-only --no-renames origin/main...HEAD 2> /dev/null)
  changed_source="git diff origin/main...HEAD"
fi

# The direct project references and the files linked in from outside the project folder (Include="..\...") of every
# project, repository-relative, read once.
declare -A scope_refs_of=()
declare -A scope_links_of=()
for csproj in src/*/*/*.csproj tests/*/*.csproj; do
  dir=${csproj%/*}
  mapfile -t refs < <(grep -o '<ProjectReference Include="[^"]*"' "$csproj" | sed -E 's/.*Include="([^"]*)"/\1/; s#\\#/#g')
  mapfile -t links < <(grep -oE '<(Compile|None|Content|EmbeddedResource) Include="\.\.[^"]*"' "$csproj" \
    | sed -E 's/.*Include="([^"]*)"/\1/; s#\\#/#g')
  scope_refs_of[$csproj]=""
  scope_links_of[$csproj]=""
  if [ ${#refs[@]} -gt 0 ]; then
    scope_refs_of[$csproj]=$(realpath -m --relative-to=. "${refs[@]/#/$dir/}" | tr '\n' ' ')
  fi
  if [ ${#links[@]} -gt 0 ]; then
    scope_links_of[$csproj]=$(realpath -m --relative-to=. "${links[@]/#/$dir/}" | tr '\n' ' ')
  fi
done

# Sets scope_projects to the project itself and every project it references, directly or through others.
scope_closure() {
  local -A seen=()
  local queue=("$1") current ref
  scope_projects=()
  while [ ${#queue[@]} -gt 0 ]; do
    current=${queue[0]}
    queue=("${queue[@]:1}")
    [ -n "${seen[$current]+set}" ] && continue
    seen[$current]=1
    scope_projects+=("$current")
    for ref in ${scope_refs_of[$current]:-}; do queue+=("$ref"); done
  done
}

# True when a changed path lies in one of the folders or is one of the files given.
scope_touches() {
  local path entry
  for path in "${changed_files[@]}"; do
    for entry in "$@"; do
      case "$path" in "$entry" | "$entry"/*) return 0 ;; esac
    done
  done
  return 1
}

# True when a changed path matches the pattern: the path itself, a folder below which it lies, or a glob (* also
# matches /).
scope_touches_glob() {
  local path
  for path in "${changed_files[@]}"; do
    # shellcheck disable=SC2254
    case "$path" in $1 | $1/*) return 0 ;; esac
  done
  return 1
}

# The files tests read from the repository at run time, as "<path pattern>|<test project that reads them>":
# - the Blazor template app (BlazorTests publishes it);
# - the bundled TinyMCE page and build (TinyMceEditorTests loads tests/data/tinymce/editor.html, #1432);
# - the reference pages: the interaction and state screenshot tests of the headless host load them (dialog/modal.html,
#   selectors/form-states.html, ...), and the demo's inspector test loads web-components/shadow-dom.html;
# - the WebAssembly spec suite (SpecSuiteTests), the test262 harness (Test262RunnerTests) and the WPT media-source clip
#   (SegmentedPlayerTests);
# - THIRD-PARTY-NOTICES.md (ThirdPartyNoticesTests) and every project file under src (DependencyRuleTests).
scope_data_rules=(
  "tests/reference-pages|tests/ManagedWebEngine.Host.Headless.Tests/ManagedWebEngine.Host.Headless.Tests.csproj"
  "tests/fixtures/BlazorSample|tests/ManagedWebEngine.Host.Headless.Tests/ManagedWebEngine.Host.Headless.Tests.csproj"
  "tests/data/tinymce|tests/ManagedWebEngine.Host.Headless.Tests/ManagedWebEngine.Host.Headless.Tests.csproj"
  "tests/reference-pages|tests/ManagedWebEngine.Host.Demo.Tests/ManagedWebEngine.Host.Demo.Tests.csproj"
  "tests/data/wasm-spec|tests/ManagedWebEngine.Wasm.Text.Tests/ManagedWebEngine.Wasm.Text.Tests.csproj"
  "tests/data/test262/harness|tests/ManagedWebEngine.Conformance.Test262.Tests/ManagedWebEngine.Conformance.Test262.Tests.csproj"
  "tests/data/wpt/media-source/mp4/test.mp4|tests/ManagedWebEngine.Media.GStreamer.Tests/ManagedWebEngine.Media.GStreamer.Tests.csproj"
  "THIRD-PARTY-NOTICES.md|tests/ManagedWebEngine.Contracts.Tests/ManagedWebEngine.Contracts.Tests.csproj"
  "src/*.csproj|tests/ManagedWebEngine.Contracts.Tests/ManagedWebEngine.Contracts.Tests.csproj"
)

# True when a changed path reaches the project: its folder, the folders of the projects it references (all of them, or
# only the direct ones with "direct") and the files they link in.
scope_reaches() {
  local csproj=$1 depth=${2:-all} project entries=() ref
  if [ "$depth" = "direct" ]; then
    scope_projects=("$csproj")
    for ref in ${scope_refs_of[$csproj]:-}; do scope_projects+=("$ref"); done
  else
    scope_closure "$csproj"
  fi
  for project in "${scope_projects[@]}"; do
    entries+=("${project%/*}")
    for ref in ${scope_links_of[$project]:-}; do entries+=("$ref"); done
  done
  scope_touches "${entries[@]}"
}

if [ "$scope_mode" = "full" ]; then
  selected_tests=("${all_test_projects[@]}")
else
  build_wide=(Directory.Build.props Directory.Packages.props global.json tests/Directory.Build.props
    .editorconfig NuGet.config nuget.config)
  if [ "$scope_mode" = "ticket" ] && scope_touches "${build_wide[@]}"; then
    scope_mode=full
    scope_reason="a build-wide file changed: full run"
    selected_tests=("${all_test_projects[@]}")
  else
    # Ticket and narrow runs alike take only what the changed paths reach directly (#1433): a test project reached only
    # through other projects runs in the review package's full run, so a ticket run stays within its 10 minutes.
    depth=direct
    for csproj in "${all_test_projects[@]}"; do
      if scope_reaches "$csproj" "$depth"; then selected_tests+=("$csproj"); fi
    done
    # Files tests read from the repository while they run (no project reference shows them), in ticket and narrow
    # runs alike (scope_data_rules above).
    for rule in "${scope_data_rules[@]}"; do
      pattern=${rule%%|*}
      csproj=${rule#*|}
      if scope_touches_glob "$pattern" && [[ " ${selected_tests[*]} " != *" $csproj "* ]]; then selected_tests+=("$csproj"); fi
    done
    html5lib_project=tests/ManagedWebEngine.Conformance.Html5Lib/ManagedWebEngine.Conformance.Html5Lib.csproj
    compare_project=tests/ManagedWebEngine.RenderCompare/ManagedWebEngine.RenderCompare.csproj
    if [ "$scope_mode" = "narrow" ]; then
      scope_touches "$(dirname "$html5lib_project")" tests/data/html5lib-tests && run_html5lib=1 || run_html5lib=0
    else
      { scope_reaches "$html5lib_project" direct || scope_touches tests/data/html5lib-tests; } && run_html5lib=1 || run_html5lib=0
    fi
    # The render step on a ticket branch (ticket and narrow alike, #1282): only the feature folders of changed reference
    # pages, every page only when the comparison runner itself changes (its folder or the WPT runner's pixel comparison
    # files it links in). An engine change that breaks another reference page shows up in the review package's full run,
    # which renders and compares every page.
    render_all=0
    scope_reaches "$compare_project" direct && render_all=1
    if [ "$render_all" -eq 1 ]; then
      run_render=1
    else
      for path in "${changed_files[@]}"; do
        case "$path" in
          tests/reference-pages/*/*)
            feature=${path#tests/reference-pages/}
            feature=${feature%%/*}
            if [ -d "tests/reference-pages/$feature" ] && [[ " ${render_features[*]} " != *" $feature "* ]]; then
              render_features+=("$feature")
            fi
            ;;
        esac
      done
      if [ ${#render_features[@]} -gt 0 ]; then run_render=1; else run_render=0; fi
    fi
    scope_reason="${#changed_files[@]} changed paths"
  fi
fi

# The WPT runs are numbers that never fail the run, all WPT reftests alone take longer than a ticket run may (and
# about half of a review package's full run), and the WPT runner reaches almost all of src: in ticket runs (#1282;
# a full run takes none without --wpt-all, #1564, below) they run only for the WPT directories that hold a changed path (cut before a support, reference or resources folder, as the runner never
# runs those), and for the default subset dom/events/ when the runner's code or a shared WPT folder (resources,
# common, fonts, images, media) changes. A changed baseline file or a file directly in tests/data/wpt (README,
# needs-javascript.txt) runs nothing. On a ticket branch Acid2 runs when the runner's code or the Acid data
# change; a full run keeps it (a few seconds). Every WPT test and Acid2 run with tests/run-autotest.sh --wpt-all, as
# the nightly workflow does and as a ticket that moves a WPT pass count does to update the baselines.
wpt_project=tests/ManagedWebEngine.Conformance.Wpt/ManagedWebEngine.Conformance.Wpt.csproj
[ "$scope_mode" = "full" ] || run_acid2=0
for path in "${changed_files[@]}"; do
  prefix=""
  case "$path" in
    "$(dirname "$wpt_project")"/baseline*.txt) ;;
    "$(dirname "$wpt_project")"/*) prefix=dom/events/; run_acid2=1 ;;
    tests/data/acid/*) run_acid2=1 ;;
    tests/data/wpt/resources/* | tests/data/wpt/common/* | tests/data/wpt/fonts/* | tests/data/wpt/images/* | \
      tests/data/wpt/media/*) prefix=dom/events/ ;;
    # The editing/ pages (#1421) run each variant's cases in one script until the engine's script time limit stops it:
    # their 95 variants take about six minutes on two cores, more than a run has left after build and tests, so a changed
    # path there runs nothing here. They run in the nightly run of every testharness.js page (--wpt-testharness-all),
    # which holds their baseline.
    tests/data/wpt/editing/*) ;;
    tests/data/wpt/*/*)
      IFS=/ read -ra parts <<< "${path#tests/data/wpt/}"
      for part in "${parts[@]:0:${#parts[@]}-1}"; do
        case "$part" in support | reference | references | resources) break ;; esac
        prefix+="$part/"
      done
      ;;
  esac
  if [ -n "$prefix" ] && [[ " ${wpt_prefixes[*]} " != *" $prefix "* ]]; then wpt_prefixes+=("$prefix"); fi
done
# A prefix below another one adds nothing (encrypted-media/util/ below encrypted-media/).
kept=()
for prefix in "${wpt_prefixes[@]}"; do
  covered=0
  for other in "${wpt_prefixes[@]}"; do
    if [ "$other" != "$prefix" ] && [[ "$prefix" == "$other"* ]]; then covered=1; fi
  done
  if [ "$covered" -eq 0 ]; then kept+=("$prefix"); fi
done
wpt_prefixes=("${kept[@]}")
if [ ${#wpt_prefixes[@]} -gt 0 ]; then run_wpt=1; else run_wpt=0; fi
# The narrow rerun (HUAIBRIDGE_TEST_NARROW=1, after a ticket run timed out) leaves the WPT runs and Acid2 out (#1433): they
# are numbers that never fail the run, and a changed WPT directory with pages that stall in the runner, or a change to the
# runner's code (which adds the dom/events/ pages), alone takes longer than the rerun may (#1421). The nightly run and
# tests/run-autotest.sh --wpt-all run every one.
# wpt_narrow_left_out names the WPT directories and Acid2 left out that way, for report.md.
wpt_narrow_left_out=()
if [ "$scope_mode" = "narrow" ]; then
  wpt_narrow_left_out=("${wpt_prefixes[@]}")
  [ "$run_acid2" -eq 1 ] && wpt_narrow_left_out+=(Acid2)
  run_wpt=0
  run_acid2=0
  wpt_prefixes=()
fi
# A full run (review packages, CI, a local run) takes no WPT step either (#1564): its build, tests and render step take
# about 19 of a review package's 20 minutes on two cores, and the WPT runs are conformance numbers that never fail the
# run, not checks of a coding regression. The WPT directories the changed paths touch run in the ticket runs (within
# their budget), and every WPT test runs nightly and with tests/run-autotest.sh --wpt-all. A ticket run that became a
# full run (a build-wide file changed) keeps its WPT steps by WPT folder. wpt_full_left_out names the directories, for
# report.md.
full_run_without_wpt=0
wpt_full_left_out=()
if [ "$scope_mode" = "full" ] && [ "${HUAIBRIDGE_TEST_SCOPE:-}" != "ticket" ]; then
  full_run_without_wpt=1
  wpt_full_left_out=("${wpt_prefixes[@]}")
  run_wpt=0
  wpt_prefixes=()
fi

# The Windows-only test projects (the WPF and WinForms web views and their sample windows) only build on Linux, their
# tests run in the Windows CI job. On a ticket branch (ticket and narrow alike, #1282) they build only when a changed
# path lies in their own folders (the control, its sample and its tests); a shared change that breaks only them (for
# example the demo engine file the samples link in) shows up in the review package's full run, which builds them all.
# Sets windows_builds_left_out to the ones a ticket run leaves out.
windows_builds_left_out=()
if [ "$scope_mode" != "full" ]; then
  windows_own_folders=(
    "tests/ManagedWebEngine.Host.Wpf.Tests/ManagedWebEngine.Host.Wpf.Tests.csproj|src/Hosts/ManagedWebEngine.Host.Wpf src/Hosts/ManagedWebEngine.Host.Wpf.Demo tests/ManagedWebEngine.Host.Wpf.Tests"
    "tests/ManagedWebEngine.Host.WinForms.Tests/ManagedWebEngine.Host.WinForms.Tests.csproj|src/Hosts/ManagedWebEngine.Host.WinForms src/Hosts/ManagedWebEngine.Host.WinForms.Demo tests/ManagedWebEngine.Host.WinForms.Tests"
  )
  for rule in "${windows_own_folders[@]}"; do
    csproj=${rule%%|*}
    read -ra folders <<< "${rule#*|}"
    if [[ " ${selected_tests[*]} " == *" $csproj "* ]] && ! scope_touches "${folders[@]}"; then
      windows_builds_left_out+=("$csproj")
      kept=()
      for project in "${selected_tests[@]}"; do [ "$project" = "$csproj" ] || kept+=("$project"); done
      selected_tests=("${kept[@]}")
    fi
  done
fi

# Test projects that need Windows (the WinForms web view and its sample window, #1264; the WPF inspector, #1265; the
# WinForms inspector, #1266): they build here (with
# EnableWindowsTargeting), but their tests need the Windows desktop runtime. tests/run-autotest.sh builds the ones the
# changed paths reach (all of them in a full run) and leaves them out of the test run by name; the Windows job of
# ci/github-actions/ci.yml runs them. Sets windows_tests_built and takes them out of selected_tests and all_test_projects.
windows_only_tests=(tests/ManagedWebEngine.Host.WinForms.Tests/ManagedWebEngine.Host.WinForms.Tests.csproj
  tests/ManagedWebEngine.Host.Wpf.DevTools.Tests/ManagedWebEngine.Host.Wpf.DevTools.Tests.csproj
  tests/ManagedWebEngine.Host.WinForms.DevTools.Tests/ManagedWebEngine.Host.WinForms.DevTools.Tests.csproj)
windows_tests_built=()
kept=()
for csproj in "${selected_tests[@]}"; do
  if [[ " ${windows_only_tests[*]} " == *" $csproj "* ]]; then windows_tests_built+=("$csproj"); else kept+=("$csproj"); fi
done
selected_tests=("${kept[@]}")
kept=()
for csproj in "${all_test_projects[@]}"; do
  [[ " ${windows_only_tests[*]} " == *" $csproj "* ]] || kept+=("$csproj")
done
all_test_projects=("${kept[@]}")

# The headless host (#1318): it references almost all of src, so building it builds the whole engine. A full run always
# builds it. A ticket or narrow run builds it (and runs tests/webgpu-probe.sh, which renders through it) only when a step
# needs it: the render step and its comparison (the probe picks the comparison's reference variant), the WPT runs and
# Acid2 (the WPT runner renders through it), or a selected test project that references it or the WebGPU backend (the
# probe's adapter, or the SwiftShader it sets up, is what their WebGPU tests see: Contracts.Tests' WgpuGpuContract, the
# demo's WebGPU sample, the headless host's GPU process tests). Sets build_headless (0 or 1).
headless_project=src/Hosts/ManagedWebEngine.Host.Headless/ManagedWebEngine.Host.Headless.csproj
webgpu_project=src/Gpu/ManagedWebEngine.Gpu.WebGpu/ManagedWebEngine.Gpu.WebGpu.csproj
build_headless=1
if [ "$scope_mode" != "full" ] && [ "$run_render" -eq 0 ] && [ "$run_wpt" -eq 0 ] && [ "$run_acid2" -eq 0 ]; then
  build_headless=0
  for csproj in "${selected_tests[@]}"; do
    # The WPF web view's tests only build here (their tests run in the Windows CI job), so they need no probe.
    [ "$csproj" = tests/ManagedWebEngine.Host.Wpf.Tests/ManagedWebEngine.Host.Wpf.Tests.csproj ] && continue
    scope_closure "$csproj"
    if [[ " ${scope_projects[*]} " == *" $headless_project "* || " ${scope_projects[*]} " == *" $webgpu_project "* ]]; then
      build_headless=1
      break
    fi
  done
fi
