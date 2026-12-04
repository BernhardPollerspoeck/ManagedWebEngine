# Sourced by tests/run-autotest.sh from the repository root. Decides which part of the suite runs.
# - Without HUAIBRIDGE_TEST_SCOPE=ticket (review packages, CI, nightly, a local run) everything runs.
# - With HUAIBRIDGE_TEST_SCOPE=ticket and HUAIBRIDGE_CHANGED_FILES (a file with one changed path per line) only the parts
#   the changed paths reach run: a test project runs when a changed path lies in its own folder, in the folder of a
#   project it references (directly or through other projects) or is a file it links in from elsewhere
#   (<Compile Include="..\...">). The html5lib suite runs when its runner's projects or its data change, the WPT runs
#   (reftests, testharness.js pages, Acid2) only when the WPT runner's own folder or the WPT or Acid data change (they
#   never fail the run, take most of a full run and would otherwise run for almost every change), and the render
#   step with its comparison when the headless host's projects change (every reference page) or only reference pages
#   change (the pages of the changed feature folders). A change to a build-wide file (Directory.Build.props,
#   Directory.Packages.props, global.json, the solution) runs everything. Documentation, CI files and the test scripts
#   map to no test project.
# - With HUAIBRIDGE_TEST_NARROW=1 as well (the rerun after a ticket run timed out) only what the changed paths reach
#   directly runs: the test projects whose own folder holds a changed path or that reference a changed project
#   themselves, the render step only for changed reference pages, the conformance suites only when their own runner or
#   data change; build-wide files map to nothing.
# Sets: scope_mode (full, ticket or narrow), scope_reason, selected_tests (the test projects' .csproj paths),
# run_html5lib, run_wpt, run_render (0 or 1) and render_features (empty: every feature folder).

scope_mode=full
scope_reason="full run"
selected_tests=()
run_html5lib=1
run_wpt=1
run_render=1
render_features=()

all_test_projects=()
for csproj in tests/*/*.csproj; do
  grep -q '<IsTestProject>false</IsTestProject>' "$csproj" || all_test_projects+=("$csproj")
done

changed_files=()
if [ "${HUAIBRIDGE_TEST_SCOPE:-}" = "ticket" ]; then
  if [ -n "${HUAIBRIDGE_CHANGED_FILES:-}" ] && [ -r "$HUAIBRIDGE_CHANGED_FILES" ]; then
    while IFS= read -r line; do
      line=${line%$'\r'}
      [ -n "$line" ] && changed_files+=("$line")
    done < "$HUAIBRIDGE_CHANGED_FILES"
    if [ "${HUAIBRIDGE_TEST_NARROW:-}" = "1" ]; then scope_mode=narrow; else scope_mode=ticket; fi
  else
    scope_reason="HUAIBRIDGE_TEST_SCOPE=ticket without a readable HUAIBRIDGE_CHANGED_FILES: full run"
  fi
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
  build_wide=(Directory.Build.props Directory.Packages.props global.json ManagedWebEngine.slnx tests/Directory.Build.props
    .editorconfig NuGet.config nuget.config)
  if [ "$scope_mode" = "ticket" ] && scope_touches "${build_wide[@]}"; then
    scope_mode=full
    scope_reason="a build-wide file changed: full run"
    selected_tests=("${all_test_projects[@]}")
  else
    if [ "$scope_mode" = "narrow" ]; then depth=direct; else depth=all; fi
    for csproj in "${all_test_projects[@]}"; do
      if scope_reaches "$csproj" "$depth"; then selected_tests+=("$csproj"); fi
    done
    html5lib_project=tests/ManagedWebEngine.Conformance.Html5Lib/ManagedWebEngine.Conformance.Html5Lib.csproj
    wpt_project=tests/ManagedWebEngine.Conformance.Wpt/ManagedWebEngine.Conformance.Wpt.csproj
    headless_project=src/Hosts/ManagedWebEngine.Host.Headless/ManagedWebEngine.Host.Headless.csproj
    compare_project=tests/ManagedWebEngine.RenderCompare/ManagedWebEngine.RenderCompare.csproj
    if [ "$scope_mode" = "narrow" ]; then
      scope_touches "$(dirname "$html5lib_project")" tests/data/html5lib-tests && run_html5lib=1 || run_html5lib=0
      scope_touches "$(dirname "$wpt_project")" tests/data/wpt tests/data/acid && run_wpt=1 || run_wpt=0
      render_all=0
      scope_touches "$(dirname "$compare_project")" && render_all=1
    else
      { scope_reaches "$html5lib_project" || scope_touches tests/data/html5lib-tests; } && run_html5lib=1 || run_html5lib=0
      # The WPT runs are numbers that never fail the run and take most of a full run, and the WPT runner reaches almost
      # all of src: on a ticket branch they run only when the runner's own code or the WPT or Acid data change. The
      # review package's full run reports them for every change.
      scope_touches "$(dirname "$wpt_project")" tests/data/wpt tests/data/acid && run_wpt=1 || run_wpt=0
      render_all=0
      { scope_reaches "$headless_project" || scope_reaches "$compare_project"; } && render_all=1
    fi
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
