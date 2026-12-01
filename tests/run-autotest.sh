#!/usr/bin/env bash
# Builds the solution, runs every test project and writes a Markdown summary.
# Usage: tests/run-autotest.sh [results-folder]   (default: artifacts/autotest)
# Exit code 0 means every test passed; any failing test or a failed build makes it non-zero.
set -uo pipefail

cd "$(dirname "$0")/.."
results="${1:-artifacts/autotest}"
rm -rf "$results"
mkdir -p "$results/trx" "$results/screenshots"
# Tests that render write their PNGs below this folder (<results>/screenshots/<feature>/<case>.png).
export MANAGEDWEBENGINE_SCREENSHOTS="$(cd "$results/screenshots" && pwd)"

dotnet test --solution ManagedWebEngine.slnx -c Release --no-ansi --no-progress \
  --results-directory "$results/trx" --report-xunit-trx 2>&1 | tee "$results/dotnet-test.log"
status=${PIPESTATUS[0]}

report="$results/report.md"
{
  echo "# Automated tests"
  echo
  if [ "$status" -eq 0 ]; then echo "Result: **passed**"; else echo "Result: **failed** (exit code $status)"; fi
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
  echo "## Left out"
  echo
  echo "None: every test project runs in the agent container (no Docker, no network services, no secrets)."
  echo "The conformance suites (WPT, test262, html5lib, Acid) run in their own tickets, not here."
  echo
  echo "## Screenshots"
  echo
  screenshots=$(cd "$results/screenshots" && find . -name '*.png' | sed 's#^\./##' | sort)
  if [ -n "$screenshots" ]; then
    echo "Hand-built display lists rendered by Paint.Skia (full page render screenshots start with the milestone integration):"
    echo
    echo "$screenshots" | sed 's#^#- `screenshots/#; s#$#`#'
  else
    echo "No screenshots were written."
  fi
} > "$report"

exit "$status"
