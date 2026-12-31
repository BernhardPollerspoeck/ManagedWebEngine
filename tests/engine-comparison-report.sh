#!/usr/bin/env bash
# The report of the workflow "Engine comparison" (ci/github-actions/engines.yml, #1498): the evidence for the switch to
# Script.IL, from the result folders its jobs left in <results-folder>, one per check and engine (wpt-jint, wpt-il,
# real-sites-jint, real-sites-il, bot-checks-*, acceptance-*, soak-*, speedometer-*, each with its <name>.log next to it).
# Writes <results-folder>/report.md: a table of both engines' figures, every WPT testharness.js directory side by side with
# the directories where Script.IL passes fewer subtests than Jint, Speedometer per step both engines finished
# (speedometer-jint/engines.md, written by the workflow before this script), and each check's own summary.
# Usage: tests/engine-comparison-report.sh <results-folder>
set -uo pipefail

results=${1:?usage: tests/engine-comparison-report.sh <results-folder>}

# The summary line a runner prints last with that prefix, or why there is none.
line() {
  local log=$1 prefix=$2 text
  text=$( [ -f "$log" ] && grep -a "^$prefix" "$log" | tail -n 1)
  if [ -n "$text" ]; then echo "${text#*: }" | sed 's/|/\\|/g'; else echo "did not run (see \`$(basename "$log")\`)"; fi
}
# A verdict.txt (status, a tab, the reason) as one cell.
verdict() {
  local status reason
  if [ -f "$results/$1/verdict.txt" ]; then
    IFS=$'\t' read -r status reason < "$results/$1/verdict.txt"
    echo "$status: ${reason//|/\\|}"
  else
    echo "did not run (see \`$1.log\`)"
  fi
}
wpt_total() {
  if [ -f "$1" ]; then awk -F '|' '/^\| \*\*Total\*\* / { gsub(/ /, "", $4); gsub(/ /, "", $5); gsub(/ /, "", $6); print $4 " of " $5 " subtests (" $6 " %)" }' "$1"; else echo "did not run"; fi
}
# The part of a Markdown file before its first heading of that level (the summary without the per-site sections).
head_of() {
  [ -f "$1" ] && awk -v stop="$2" 'NR == 1 && /^#/ { next } index($0, stop) == 1 { exit } { print }' "$1" | sed -e 's/^## /### /' -e '/!\[/d'
}

{
  echo "# Engine comparison: Jint and Script.IL"
  echo
  echo "Commit \`$(git rev-parse --short HEAD 2> /dev/null || echo unknown)\`, $(date -u '+%Y-%m-%d %H:%M') UTC. The evidence #1498 asks for before Script.IL becomes the default: every check on Jint and once more on Script.IL."
  echo
  echo "| Check | Jint | Script.IL |"
  echo "|---|---|---|"
  echo "| WPT testharness, every page | $(wpt_total "$results/wpt-jint/per-dir.md") | $(wpt_total "$results/wpt-il/per-dir.md") |"
  echo "| Real sites | $(line "$results/real-sites-jint.log" "Real sites (Jint): ") | $(line "$results/real-sites-il.log" "Real sites (Script.IL): ") |"
  echo "| Bot checks | $(line "$results/bot-checks-jint.log" "Real sites (Jint): ") | $(line "$results/bot-checks-il.log" "Real sites (Script.IL): ") |"
  echo "| Acceptance of real sites | $(verdict acceptance-jint) | $(verdict acceptance-il) |"
  echo "| Soak run | $(verdict soak-jint) | $(verdict soak-il) |"
  echo "| Speedometer 3 | $(line "$results/speedometer-jint.log" "Speedometer 3: ManagedWebEngine ") | $(line "$results/speedometer-il.log" "Speedometer 3: ManagedWebEngine (Script.IL) ") |"
  echo

  echo "## WPT testharness.js pages per directory"
  echo
  if [ -f "$results/wpt-jint/per-dir.md" ] && [ -f "$results/wpt-il/per-dir.md" ]; then
    awk -F '|' '
      function trim(text) { gsub(/^ +| +$/, "", text); return text }
      FNR <= 2 || NF < 6 { next }
      { dir = trim($2) }
      FILENAME == ARGV[1] { if (!(dir in pages)) order[++n] = dir; pages[dir] = trim($3); jp[dir] = trim($4); jt[dir] = trim($5) }
      FILENAME == ARGV[2] { if (!(dir in pages)) { order[++n] = dir; pages[dir] = trim($3) } ip[dir] = trim($4); it[dir] = trim($5) }
      END {
        for (i = 1; i <= n; i++) { d = order[i]; if (d != "**Total**" && (d in jp) && (ip[d] + 0) < (jp[d] + 0)) worse[++w] = d }
        print "Script.IL passes fewer subtests than Jint in **" w + 0 "** directories" (w ? ": " : ".")
        for (i = 1; i <= w; i++) print "- `" worse[i] "`: Jint " jp[worse[i]] ", Script.IL " ip[worse[i]]
        print ""
        print "| Directory | Pages | Jint passed | of | Script.IL passed | of | Script.IL − Jint |"
        print "|---|---:|---:|---:|---:|---:|---:|"
        for (i = 1; i <= n; i++) {
          d = order[i]
          print "| " d " | " pages[d] " | " jp[d] " | " jt[d] " | " ip[d] " | " it[d] " | " (ip[d] - jp[d]) " |"
        }
      }' "$results/wpt-jint/per-dir.md" "$results/wpt-il/per-dir.md"
  else
    echo "Did not run on both engines (see \`wpt-jint.log\` and \`wpt-il.log\`)."
  fi
  echo

  if [ -f "$results/speedometer-jint/engines.md" ]; then
    cat "$results/speedometer-jint/engines.md"
  else
    echo "## Speedometer 3: Jint and Script.IL"
    echo
    echo "The comparison per step did not run (see \`speedometer-il.log\`)."
  fi
  echo

  for engine in jint il; do
    label=Jint; [ "$engine" = il ] && label=Script.IL
    echo "## Acceptance of real sites ($label)"
    echo
    head_of "$results/acceptance-$engine/report.md" "## " || echo "Did not run (see \`acceptance-$engine.log\`)."
    echo
    echo "## Soak run ($label)"
    echo
    head_of "$results/soak-$engine/report.md" "# " || echo "Did not run (see \`soak-$engine.log\`)."
    echo
    echo "## Real sites ($label)"
    echo
    head_of "$results/real-sites-$engine/summary.md" "### " || echo "Did not run (see \`real-sites-$engine.log\`)."
    echo
    echo "## Bot checks ($label)"
    echo
    head_of "$results/bot-checks-$engine/summary.md" "### " || echo "Did not run (see \`bot-checks-$engine.log\`)."
    echo
  done
} > "$results/report.md"
echo "Engine comparison report: $results/report.md"
