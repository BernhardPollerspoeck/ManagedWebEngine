#!/usr/bin/env bash
# Names the commit that caused the regressions of a gated run (#1501): for every suite whose gate found regressions
# (<results>/<suite>/regressions.txt of tests/run-autotest.sh --gate), git bisect run between the commit of the last green
# nightly run and HEAD, in a worktree of its own, with a build and a run of only the affected tests (--only) at each step.
# The result goes as the section "Rückschritte: Bisect" at the end of <results>/report.md: the commit (hash, title, pull
# request) with its tests, or the commit range it narrowed down to when the time budget ran out. When the tests of a suite
# broke in more than one commit, each commit is named with its own tests: after a commit is found, the tests that pass
# there are bisected again between it and HEAD. It reverts nothing.
# Usage: tests/bisect-regression.sh [--budget-minutes 90] <good commit> [results-folder]
#        (default results folder: artifacts/autotest; an empty good commit only writes that none was found)
#   --budget-minutes  the time for all suites together (default 90); once it is used up, the bisect stops and the report
#                     names the range left, and suites not started yet get the whole range; the checks of both ends
#                     run under it too.
# A step that does not build, or whose runner fails otherwise, is skipped (exit code 125 to git bisect). Before the
# bisect of a suite both ends are checked: a test that passes at HEAD now, or fails at the good commit too, has no commit to
# find (flaky, or the environment) and the report says so; one that fails at the good commit where it was not on the
# suite's list yet is named with the commits that changed the list.
# The pull request comes from the GitHub API (gh with GH_TOKEN and GITHUB_REPOSITORY, the nightly workflow); otherwise the
# report names the merge commit that brought the commit into HEAD.
# Exit code 0 when the report section was written (whatever it found), 2 on wrong arguments.
set -uo pipefail

# The step of git bisect run, in the bisect worktree (this script runs as a copy outside it): build the suite's runner,
# run it with --gate against the affected tests only, and map the result to good (0), bad (1) or skip (125).
if [ "${1:-}" = "--step" ]; then
  suite=$2 only=$3 out=$4/$(git rev-parse HEAD)
  commit=$(git rev-parse --short HEAD)
  rm -rf "$out" && mkdir -p "$out"
  # A baseline file of its own (it need not exist) whose list is the affected tests: the gate fails when one of them does
  # not pass, whatever the commit's own baseline lists.
  baseline="$out/bisect.txt"
  cp "$only" "$out/bisect-passed.txt"
  case "$suite" in
    html5lib) project=tests/ManagedWebEngine.Conformance.Html5Lib
      args=(--gate --only "$only" tests/data/html5lib-tests/tree-construction "$out" "$baseline") ;;
    wpt) project=tests/ManagedWebEngine.Conformance.Wpt
      args=(--gate --only "$only" tests/data/wpt "$out" "$baseline") ;;
    wpt-testharness) project=tests/ManagedWebEngine.Conformance.Wpt
      args=(--gate --only "$only" --testharness tests/data/wpt "$out" "$baseline") ;;
    wpt-testharness-il) project=tests/ManagedWebEngine.Conformance.Wpt
      args=(--gate --only "$only" --engine il --testharness tests/data/wpt "$out" "$baseline") ;;
    wasm-spec) project=tests/ManagedWebEngine.Conformance.WasmSpec
      args=(--gate --only "$only" tests/data/wasm-spec "$out" "$baseline") ;;
    test262) project=tests/ManagedWebEngine.Conformance.Test262
      args=(--gate --only "$only" tests/data/test262 "$out" "$baseline") ;;
    test262-parser) project=tests/ManagedWebEngine.Conformance.Test262
      args=(--gate --only "$only" --parser tests/data/test262 "$out" "$baseline") ;;
    test262-il) project=tests/ManagedWebEngine.Conformance.Test262
      args=(--gate --only "$only" --engine il tests/data/test262 "$out" "$baseline") ;;
    test262-intl402) project=tests/ManagedWebEngine.Conformance.Test262
      args=(--gate --only "$only" --engine il --intl402 tests/data/test262 "$out" "$baseline") ;;
    acid1) project=tests/ManagedWebEngine.Conformance.Wpt
      args=(--gate --acid1 tests/data/acid/acid1 "$out" "$out/shots" "$baseline") ;;
    acid2) project=tests/ManagedWebEngine.Conformance.Wpt
      args=(--gate --acid2 tests/data/acid/acid2 "$out" "$out/shots" "$baseline") ;;
    acid3) project=tests/ManagedWebEngine.Conformance.Wpt
      args=(--gate --acid3 tests/data/acid/acid3 "$out" "$out/shots" "$baseline") ;;
    speedometer) project=tests/ManagedWebEngine.Benchmarks.Speedometer
      args=(tests/data/speedometer "$out" --gate --baseline "$out/bisect-passed.txt")
      while IFS= read -r workload; do [ -n "$workload" ] && args+=(--workload "$workload"); done < "$only" ;;
    *) echo "Unknown suite $suite" >&2; exit 125 ;;
  esac
  if ! dotnet build "$project" -c Release > "$out/build.log" 2>&1; then
    echo "$commit: $suite: the build failed, skipped"
    exit 125
  fi
  dotnet run --project "$project" -c Release --no-build -- "${args[@]}" > "$out/run.log" 2>&1
  code=$?
  case "$code" in
    0) echo "$commit: $suite: the tests pass (good)"; exit 0 ;;
    3) echo "$commit: $suite: $(grep -c . "$out/regressions.txt" 2>/dev/null || echo some) of the tests fail (bad)"; exit 1 ;;
    *) echo "$commit: $suite: the runner exited with $code, skipped"; exit 125 ;;
  esac
fi

budget_minutes=90
while [ $# -gt 0 ]; do
  case "$1" in
    --budget-minutes) budget_minutes=$2; shift 2 ;;
    *) break ;;
  esac
done
if [ $# -lt 1 ]; then
  echo "Usage: tests/bisect-regression.sh [--budget-minutes 90] <good commit> [results-folder]" >&2
  exit 2
fi
good=$1
cd "$(dirname "$0")/.."
results=$(realpath -m "${2:-artifacts/autotest}")
report="$results/report.md"
deadline=$(($(date +%s) + budget_minutes * 60))
head_commit=$(git rev-parse HEAD)

# The suites in the order of run-autotest.sh: results folder, title and the list of the passed tests the nightly run gates
# against (to tell a test that came onto the list after the last green commit from one that fails there; Speedometer's
# workloads have none, so a workload that fails there counts as flaky or the environment).
suites=("html5lib|html5lib|tests/ManagedWebEngine.Conformance.Html5Lib/baseline-passed.txt"
  "wpt|WPT reftests|tests/ManagedWebEngine.Conformance.Wpt/baseline-passed.txt"
  "wpt-testharness|WPT testharness|tests/ManagedWebEngine.Conformance.Wpt/baseline-testharness-all-passed.txt"
  "wpt-testharness-il|WPT testharness (own engine)|tests/ManagedWebEngine.Conformance.Wpt/baseline-testharness-il-passed.txt"
  "wasm-spec|WebAssembly spec|tests/ManagedWebEngine.Conformance.WasmSpec/baseline-passed.txt"
  "test262|test262|tests/ManagedWebEngine.Conformance.Test262/baseline-passed.txt"
  "test262-parser|test262 syntax (own parser)|tests/ManagedWebEngine.Conformance.Test262/baseline-parser-passed.txt"
  "test262-il|test262 (own engine)|tests/ManagedWebEngine.Conformance.Test262/baseline-il-passed.txt"
  "test262-intl402|test262 intl402 (own engine)|tests/ManagedWebEngine.Conformance.Test262/baseline-intl402-passed.txt"
  "acid1|Acid1|tests/ManagedWebEngine.Conformance.Wpt/baseline-acid1-passed.txt"
  "acid2|Acid2|tests/ManagedWebEngine.Conformance.Wpt/baseline-acid2-passed.txt"
  "acid3|Acid3|tests/ManagedWebEngine.Conformance.Wpt/baseline-acid3-passed.txt"
  "speedometer|Speedometer 3|")
affected=()
for row in "${suites[@]}"; do
  if [ -s "$results/${row%%|*}/regressions.txt" ]; then affected+=("$row"); fi
done

# One line about a commit: short hash, title, and its pull request.
describe() {
  local sha=$1 pr="" merge
  if [ -n "${GH_TOKEN:-}" ] && [ -n "${GITHUB_REPOSITORY:-}" ] && command -v gh > /dev/null 2>&1; then
    pr=$(gh api "repos/$GITHUB_REPOSITORY/commits/$sha/pulls" --jq '.[0] | select(. != null) | "#\(.number) \(.title)"' 2>/dev/null)
  fi
  if [ -z "$pr" ]; then
    # The oldest commit of HEAD's first-parent line that contains it: the merge that brought it in (none when it lies on
    # that line itself).
    merge=$(git rev-list --first-parent --ancestry-path="$sha" "$sha..$head_commit" 2>/dev/null | tail -n 1)
    if [ -n "$merge" ] && ! git rev-list --first-parent "$head_commit" | grep -x "$(git rev-parse "$sha")" > /dev/null; then
      pr="not known; merged with \`$(git rev-parse --short "$merge")\` $(git log -1 --format=%s "$merge")"
    else
      pr="not known (no merge on the way to HEAD)"
    fi
  fi
  printf '`%s` %s (pull request: %s)' "$(git rev-parse --short "$sha")" "$(git log -1 --format=%s "$sha")" "$pr"
}

# The affected tests of a suite, at most 20, as a Markdown list.
tests_of() {
  local file=$1 count
  count=$(grep -c . "$file")
  head -n 20 "$file" | sed 's/\t/ › /g; s/^/- `/; s/$/`/'
  if [ "$count" -gt 20 ]; then echo "- and $((count - 20)) more in \`${file#"$results"/}\`"; fi
}

# The commits of a range, at most 20, as a Markdown list.
commits_of() {
  local list count
  list=$(git rev-list "$@")
  count=$(echo "$list" | grep -c .)
  if [ "$count" -eq 0 ]; then echo "- none"; return; fi
  echo "$list" | head -n 20 | while read -r sha; do echo "- $(describe "$sha")"; done
  if [ "$count" -gt 20 ]; then echo "- and $((count - 20)) more"; fi
}

section=$(mktemp)
{
  echo
  echo "## Rückschritte: Bisect"
  echo
} > "$section"

if [ ${#affected[@]} -eq 0 ]; then
  echo "No conformance suite has regressions (\`<suite>/regressions.txt\`): nothing to bisect." >> "$section"
elif [ -z "$good" ] || ! git cat-file -e "$good^{commit}" 2>/dev/null || ! git merge-base --is-ancestor "$good" HEAD; then
  {
    if [ -z "$good" ]; then
      echo "No last green nightly run whose commit is an ancestor of HEAD was found, so there is no range to bisect."
    else
      echo "The commit of the last green nightly run, \`$good\`, is not in this checkout's history before HEAD, so there is no range to bisect."
    fi
    echo
    for row in "${affected[@]}"; do
      IFS='|' read -r _ title _ <<< "$row"
      echo "### $title"
      echo
      tests_of "$results/${row%%|*}/regressions.txt"
      echo
    done
  } >> "$section"
else
  work=$(mktemp -d)
  tree="$work/tree"
  git worktree add --detach "$tree" "$head_commit" > /dev/null 2>&1
  trap 'git -C "$tree" bisect reset > /dev/null 2>&1; git worktree remove --force "$tree" > /dev/null 2>&1; rm -rf "$work"' EXIT
  cp "$0" "$work/step.sh"
  range_count=$(git rev-list --count "$good..$head_commit")
  echo "Between the last green nightly run \`$(git rev-parse --short "$good")\` and HEAD \`$(git rev-parse --short "$head_commit")\` ($range_count commits), with a build and only the affected tests (\`--only\`) at each step; time budget $budget_minutes minutes. Steps: \`bisect/<suite>/steps.log\`." >> "$section"
  echo >> "$section"
  # A run of the step at a commit, under what is left of the time budget: 0 good, 1 bad, 125 skipped, 124 out of time.
  step_at() {
    local commit=$1 left=$((deadline - $(date +%s)))
    [ "$left" -gt 0 ] || return 124
    (cd "$tree" && git checkout -q --detach "$commit" && timeout --kill-after=30 "$left" bash "$work/step.sh" --step "$suite" "$only" "$out") >> "$log" 2>&1
    local code=$?
    [ "$code" -eq 137 ] && code=124
    return "$code"
  }
  for row in "${affected[@]}"; do
    IFS='|' read -r suite title list_path <<< "$row"
    log="$results/bisect/$suite/steps.log"
    mkdir -p "$results/bisect/$suite"
    only="$results/bisect/$suite/tests.txt"
    out="$work/out-$suite"
    LC_ALL=C sort -u "$results/$suite/regressions.txt" > "$only"
    {
      echo "### $title"
      echo
      echo "Tests ($(grep -c . "$only")):"
      echo
      tests_of "$only"
      echo
    } >> "$section"
    if [ "$(date +%s)" -ge "$deadline" ]; then
      echo "Not bisected: the time budget was used up by the suites before. The commit lies in \`$(git rev-parse --short "$good")..$(git rev-parse --short "$head_commit")\` ($range_count commits)." >> "$section"
      echo >> "$section"
      continue
    fi
    # Both ends first, per test: only the tests that fail at HEAD again and pass at the last green commit have a commit to
    # find; the others are named and left out of the bisect.
    step_at "$head_commit"; head_result=$?
    step_at "$good"; good_result=$?
    head_out="$out/$head_commit" good_out="$out/$(git rev-parse "$good")"
    if [ "$head_result" -eq 124 ] || [ "$good_result" -eq 124 ]; then
      echo "Not bisected: the time budget ran out while both ends were checked. The commit lies in \`$(git rev-parse --short "$good")..$(git rev-parse --short "$head_commit")\` ($range_count commits)." >> "$section"
      echo >> "$section"
      continue
    fi
    if [ "$head_result" -eq 0 ]; then
      echo "Not bisected: the tests pass at HEAD on a second run (flaky, or the environment of the run). See \`bisect/$suite/steps.log\`." >> "$section"
      echo >> "$section"
      continue
    fi
    if [ "$head_result" -eq 1 ] && [ -f "$head_out/regressions.txt" ]; then
      LC_ALL=C comm -23 "$only" <(LC_ALL=C sort -u "$head_out/regressions.txt") > "$results/bisect/$suite/passed-at-head.txt"
      if [ -s "$results/bisect/$suite/passed-at-head.txt" ]; then
        {
          echo "Pass at HEAD on a second run (flaky, left out of the bisect):"
          echo
          tests_of "$results/bisect/$suite/passed-at-head.txt"
          echo
        } >> "$section"
        LC_ALL=C comm -12 "$only" <(LC_ALL=C sort -u "$head_out/regressions.txt") > "$only.left"
        mv "$only.left" "$only"
      fi
    fi
    if [ "$good_result" -eq 1 ] && [ -f "$good_out/regressions.txt" ]; then
      # A test that fails at the last green commit was either not on the suite's list there yet (it came onto the list
      # within the range: new tests, or a list taken over) or is flaky or a matter of the environment of the run.
      LC_ALL=C comm -12 "$only" <(LC_ALL=C sort -u "$good_out/regressions.txt") > "$work/failed-at-good"
      if [ -n "$list_path" ]; then
        git show "$good:$list_path" 2> /dev/null | LC_ALL=C sort -u > "$work/listed-at-good"
      else
        cp "$work/failed-at-good" "$work/listed-at-good"
      fi
      LC_ALL=C comm -12 "$work/failed-at-good" "$work/listed-at-good" > "$results/bisect/$suite/failed-at-good.txt"
      LC_ALL=C comm -23 "$work/failed-at-good" "$work/listed-at-good" > "$results/bisect/$suite/listed-after-good.txt"
      if [ -s "$results/bisect/$suite/failed-at-good.txt" ]; then
        {
          echo "Fail at the last green commit \`$(git rev-parse --short "$good")\` too, where they were on the list (flaky, or the environment of the run, not a commit; left out of the bisect):"
          echo
          tests_of "$results/bisect/$suite/failed-at-good.txt"
          echo
        } >> "$section"
      fi
      if [ -s "$results/bisect/$suite/listed-after-good.txt" ]; then
        {
          echo "Not on \`$list_path\` at the last green commit \`$(git rev-parse --short "$good")\` and failing there (they came onto the list within the range; no good end to bisect from, left out). The commits of the range that change the list:"
          echo
          tests_of "$results/bisect/$suite/listed-after-good.txt"
          echo
          commits_of "$good..$head_commit" -- "$list_path"
          echo
        } >> "$section"
      fi
      LC_ALL=C comm -23 "$only" "$work/failed-at-good" > "$only.left"
      mv "$only.left" "$only"
    fi
    if [ ! -s "$only" ]; then
      echo "Not bisected: no test is left that fails at HEAD and passes at the last green commit. See \`bisect/$suite/steps.log\`." >> "$section"
      echo >> "$section"
      continue
    fi
    if [ "$good_result" -eq 1 ] || [ "$head_result" -eq 1 ]; then
      {
        echo "Bisected over the $(grep -c . "$only") tests that fail at HEAD and pass at the last green commit."
        echo
      } >> "$section"
    fi
    # One bisect per commit that caused some of the tests: once it is found, the tests that fail there are its tests, and
    # the others (they pass there) are bisected again between it and HEAD, so each test gets its own commit.
    lower=$good round=0
    cp "$only" "$results/bisect/$suite/tests-left.txt"
    only="$results/bisect/$suite/tests-left.txt"
    while [ -s "$only" ]; do
      round=$((round + 1))
      left=$((deadline - $(date +%s)))
      timed_out=0
      if [ "$left" -le 0 ]; then
        timed_out=1
      else
        (
          cd "$tree" || exit 1
          git bisect start "$head_commit" "$lower" > /dev/null
          timeout --kill-after=30 "$left" git bisect run bash "$work/step.sh" --step "$suite" "$only" "$out"
        ) >> "$log" 2>&1
        code=$?
        if [ "$code" -eq 124 ] || [ "$code" -eq 137 ]; then timed_out=1; fi
      fi
      bad=$(git -C "$tree" rev-parse -q --verify refs/bisect/bad 2>/dev/null || echo "$head_commit")
      goods=$(git -C "$tree" for-each-ref --format='%(objectname)' 'refs/bisect/good-*')
      [ -n "$goods" ] || goods=$lower
      # shellcheck disable=SC2086
      candidates=$(git rev-list "$bad" --not $goods | grep -c .)
      git -C "$tree" bisect reset > /dev/null 2>&1
      if [ "$candidates" -ne 1 ]; then
        {
          if [ "$timed_out" -eq 1 ]; then
            # shellcheck disable=SC2086
            newest_good=$(git rev-list --topo-order --no-walk $goods | head -n 1)
            echo "The time budget ran out: the commit of the $(grep -c . "$only") tests left lies in **\`$(git rev-parse --short "$newest_good")..$(git rev-parse --short "$bad")\`** ($candidates commits):"
          else
            echo "The commit of the $(grep -c . "$only") tests left is narrowed down to $candidates commits (steps that did not build or run were skipped):"
          fi
          echo
          # shellcheck disable=SC2086
          commits_of "$bad" --not $goods
          echo
        } >> "$section"
        [ "$(grep -c . "$only")" -lt "$(grep -c . "$results/bisect/$suite/tests.txt")" ] && { echo "Tests left:"; echo; tests_of "$only"; echo; } >> "$section"
        break
      fi
      # The tests that fail at the commit found are its own; without a result there (it was not run with this list) all are.
      bad=$(git rev-parse "$bad")
      if [ -f "$out/$bad/regressions.txt" ]; then
        LC_ALL=C comm -12 "$only" <(LC_ALL=C sort -u "$out/$bad/regressions.txt") > "$results/bisect/$suite/caused-$round.txt"
      fi
      [ -s "$results/bisect/$suite/caused-$round.txt" ] || cp "$only" "$results/bisect/$suite/caused-$round.txt"
      {
        echo "**Caused by** $(describe "$bad"). Its tests ($(grep -c . "$results/bisect/$suite/caused-$round.txt")):"
        echo
        tests_of "$results/bisect/$suite/caused-$round.txt"
        [ "$round" -eq 1 ] && [ "$good_result" -eq 125 ] && { echo; echo "(The last green commit could not be checked: it did not build or its runner failed; the bisect took it as good.)"; }
        echo
      } >> "$section"
      LC_ALL=C comm -23 "$only" "$results/bisect/$suite/caused-$round.txt" > "$only.left"
      mv "$only.left" "$only"
      lower=$bad
    done
    only="$results/bisect/$suite/tests.txt"
  done
fi

# Missing test classes and newly skipped tests (run-autotest.sh --gate, against tests/gate-*.txt) are not bisected: a longer
# --filter-not-class list or a new Skip is one line of a commit of the range, which the report names.
if [ -s "$results/gate/missing-classes.txt" ] || [ -s "$results/gate/newly-skipped.txt" ]; then
  {
    echo "### Test classes"
    echo
    if [ -n "$good" ] && git cat-file -e "$good^{commit}" 2>/dev/null; then
      echo "The missing test classes and newly skipped tests (section \"Rückschritte\") are not bisected; they came with a commit of \`$(git rev-parse --short "$good")..$(git rev-parse --short "$head_commit")\` ($(git rev-list --count "$good..$head_commit") commits). The commits of the range that change \`tests/run-autotest.sh\` or \`tests/test-scope.sh\` (the lists of the classes left out):"
      echo
      commits_of "$good..$head_commit" -- tests/run-autotest.sh tests/test-scope.sh
    else
      echo "The missing test classes and newly skipped tests (section \"Rückschritte\") are not bisected, and without a last green commit there is no range."
    fi
    echo
  } >> "$section"
fi

cat "$section" >> "$report"
cat "$section"
rm -f "$section"
exit 0
