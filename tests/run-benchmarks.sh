#!/usr/bin/env bash
# Runs the BenchmarkDotNet suite (tests/ManagedWebEngine.Benchmarks) with a short job and writes a Markdown summary.
# Not part of the autotest run.
# Usage: tests/run-benchmarks.sh [results-folder] [BenchmarkDotNet arguments]   (default: artifacts/benchmarks, --filter '*')
# Example: tests/run-benchmarks.sh artifacts/benchmarks --filter '*Layout*'
set -uo pipefail

cd "$(dirname "$0")/.."
results="${1:-artifacts/benchmarks}"
shift || true
if [ $# -eq 0 ]; then set -- --filter '*'; fi
rm -rf "$results"
mkdir -p "$results"
results="$(cd "$results" && pwd)"

dotnet run --project tests/ManagedWebEngine.Benchmarks -c Release -- --artifacts "$results/bdn" "$@" \
  2>&1 | tee "$results/benchmarks.log"
status=${PIPESTATUS[0]}

summary="$results/summary.md"
{
  echo "# Benchmarks"
  echo
  echo "BenchmarkDotNet, short job (1 launch, 3 warm-up and 3 measured iterations of about 100 ms, in process), $(date -u '+%Y-%m-%d %H:%M UTC')."
  echo "Phases on a 1024x768 viewport: Parse (HTML to DOM), Style (full cascade), Layout, PaintAndRaster (display list and Skia raster of the viewport), FullRender (headless host, navigation to PNG, full page)."
  echo
  shopt -s nullglob
  reports=("$results"/bdn/results/*-report-github.md)
  if [ ${#reports[@]} -gt 0 ]; then
    for report in "${reports[@]}"; do cat "$report"; echo; done
  else
    echo "No benchmark results: the run failed (exit code $status). See \`benchmarks.log\`."
  fi
} > "$summary"
echo "Summary: $summary"

exit "$status"
