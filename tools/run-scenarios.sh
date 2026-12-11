#!/usr/bin/env bash
# Runs Godot scenario tests headless, one Godot process per scenario.
#
#   tools/run-scenarios.sh              # every scenario
#   tools/run-scenarios.sh boot         # only the named ones
#
# Godot binary: $GODOT, else the local Windows install from CLAUDE.md.
# Build the C# project and import the project first (CLAUDE.md, "Scenarios").
#
# A scenario passes when Godot exits with the expected code (0, or 1 for
# self-tests that must fail) and, for scenarios expected to pass, the log has
# no "ERROR:" or "SCRIPT ERROR:" lines (Godot logs exceptions thrown in
# gameplay callbacks instead of crashing).
set -uo pipefail

cd "$(dirname "$0")/.."
GODOT="${GODOT:-/d/Dev/Tools/Godot/4.8/Godot_v4.8-stable_mono_win64/Godot_v4.8-stable_mono_win64_console.exe}"
TIMEOUT="${SCENARIO_TIMEOUT:-120}"
GODOT_ARGS=(--headless --path . --fixed-fps 60)

list=$("$GODOT" "${GODOT_ARGS[@]}" -- --list-scenarios 2>&1 | tr -d '\r' | grep '^SCENARIO ')
if [ -z "$list" ]; then
  echo "No scenarios found. Is the C# project built? (dotnet build Ashgate.sln)" >&2
  exit 1
fi

for want_name in "$@"; do
  if ! grep -q "^SCENARIO $want_name " <<<"$list"; then
    echo "Unknown scenario: $want_name" >&2
    exit 1
  fi
done

failed=0
ran=0
while read -r _ name expected; do
  if [ $# -gt 0 ] && [[ ! " $* " == *" $name "* ]]; then continue; fi
  ran=$((ran + 1))
  log=$(timeout "$TIMEOUT" "$GODOT" "${GODOT_ARGS[@]}" -- --scenario "$name" 2>&1 | tr -d '\r')
  code=${PIPESTATUS[0]}

  want=0
  [ "$expected" = fail ] && want=1
  errors=""
  [ "$expected" = pass ] && errors=$(grep -E '^(ERROR|SCRIPT ERROR):' <<<"$log")

  if [ "$code" -eq "$want" ] && [ -z "$errors" ]; then
    if [ "$expected" = fail ]; then
      echo "PASS  $name (failed as expected)"
    else
      echo "PASS  $name"
    fi
  else
    failed=$((failed + 1))
    if [ "$code" -eq 124 ]; then
      echo "FAIL  $name (timed out after ${TIMEOUT}s)"
    elif [ "$code" -ne "$want" ]; then
      echo "FAIL  $name (exit code $code, expected $want)"
    else
      echo "FAIL  $name (errors in the log)"
    fi
    grep -E '^\[scenario\]|^(ERROR|SCRIPT ERROR):' <<<"$log" | tail -20 | sed 's/^/      /'
  fi
done <<<"$list"

echo "$((ran - failed)) of $ran scenarios as expected"
[ "$failed" -eq 0 ]
