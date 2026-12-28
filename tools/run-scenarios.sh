#!/usr/bin/env bash
# Runs Godot scenario tests headless, one Godot process per scenario.
#
#   tools/run-scenarios.sh              # every scenario
#   tools/run-scenarios.sh boot         # only the named ones
#
# Godot binary: $GODOT, else the local Windows install from CLAUDE.md.
# Build the C# project and import the project first (CLAUDE.md, "Scenarios").
#
# A scenario passes when Godot exits 0, the runner printed its own PASS line
# (so a stray Quit(0) from game code doesn't count), and the log has no
# "ERROR:" or "SCRIPT ERROR:" lines. The runner already fails on logged errors;
# the grep is a second net. Self-tests that must fail need exit 1 and a failed
# check (or a timed-out wait) in the log, so a scene that doesn't load doesn't
# count as "failed as expected". Exit code 2 is an ERROR: the scenario couldn't
# set up what it tests (a server child didn't start), or left a child process
# running.
# Self-tests that must end as an ERROR need exit 2 and the runner's ERROR line.
# A failure shows the child processes' (servers', bots') lines: all of them for the first two failures, the last few
# after that; a run that timed out or crashed shows the last lines its children wrote to $ASHGATE_CHILD_LOG_DIR.
set -uo pipefail

cd "$(dirname "$0")/.."
GODOT="${GODOT:-/d/Dev/Tools/Godot/4.8/Godot_v4.8-stable_mono_win64/Godot_v4.8-stable_mono_win64_console.exe}"
TIMEOUT="${SCENARIO_TIMEOUT:-120}"
GODOT_ARGS=(--headless --path . --fixed-fps 60)

listing=$(timeout "$TIMEOUT" "$GODOT" "${GODOT_ARGS[@]}" -- --list-scenarios 2>&1 | tr -d '\r')
list=$(grep '^SCENARIO ' <<<"$listing")
if [ -z "$list" ]; then
  echo "Could not list scenarios. Is the C# project built and imported? (see CLAUDE.md, Scenarios)" >&2
  grep -E '^\[scenario\]|^(ERROR|SCRIPT ERROR):' <<<"$listing" | tail -10 >&2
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
# Full child-process lines for the first failures only; later ones get their last lines, so one regression can't flood the log.
FULL_CHILD_FAILURES=2
CHILD_TAIL=20
EARLY_TAIL=100
while read -r _ name expected; do
  if [ $# -gt 0 ] && [[ ! " $* " == *" $name "* ]]; then continue; fi
  ran=$((ran + 1))
  # Each child process's lines are copied here as they are read, for a run that times out or crashes before printing them.
  child_dir=$(mktemp -d)
  child_dir_native=$(cygpath -w "$child_dir" 2>/dev/null || echo "$child_dir")
  log=$(ASHGATE_CHILD_LOG_DIR="$child_dir_native" timeout "$TIMEOUT" "$GODOT" "${GODOT_ARGS[@]}" -- --scenario "$name" 2>&1 | tr -d '\r')
  code=$?   # Godot's exit code (pipefail), or 124 on timeout

  want=0
  [ "$expected" = fail ] && want=1
  [ "$expected" = error ] && want=2
  errors=""
  marker=""
  leftover=""
  if [ "$expected" = pass ]; then
    errors=$(grep -E '^(ERROR|SCRIPT ERROR):' <<<"$log")
    grep -q "^\[scenario\] $name: PASS" <<<"$log" && marker=ok
  elif [ "$expected" = error ]; then
    grep -qE "^\[scenario\] $name: ERROR \(" <<<"$log" && marker=ok
    # A child left running also exits 2; it is never the setup error a self-test expects.
    grep -q '^\[scenario\] LEFT RUNNING: ' <<<"$log" && leftover=yes
  else
    grep -qE "^\[scenario\] $name: FAIL \(frame [0-9]+: (check failed|timed out after)" <<<"$log" && marker=ok
  fi

  if [ "$code" -eq "$want" ] && [ -z "$errors" ] && [ -n "$marker" ] && [ -z "$leftover" ]; then
    if [ "$expected" = fail ]; then
      echo "PASS  $name (failed as expected)"
    elif [ "$expected" = error ]; then
      echo "PASS  $name (setup error as expected)"
    else
      echo "PASS  $name"
    fi
    grep -E '^\[scenario\] frame [0-9]+: measured: ' <<<"$log" | sed 's/^\[scenario\] frame [0-9]*: /      /'
  else
    failed=$((failed + 1))
    if [ "$code" -eq 124 ]; then
      echo "FAIL  $name (timed out after ${TIMEOUT}s)"
    elif [ "$code" -eq 2 ] && [ "$expected" != error ]; then
      # The runner's exit code for a setup that didn't work or a child process left running: nothing was tested.
      echo "ERROR $name (setup error or a child process left running)"
    elif [ "$code" -ne "$want" ]; then
      echo "FAIL  $name (exit code $code, expected $want)"
    elif [ -n "$errors" ]; then
      echo "FAIL  $name (errors in the log)"
      # The cause, leak lines included: they often come after the PASS line, and the tail below leaves them out.
      awk '!seen[$0]++' <<<"$errors" | head -10 | sed 's/^/      /'
      shown_errors=yes
    elif [ -n "$leftover" ]; then
      echo "FAIL  $name (exited 2, but it left a child process running)"
    elif [ "$expected" = pass ]; then
      echo "FAIL  $name (exited 0 without the runner's PASS line; did game code quit early?)"
    elif [ "$expected" = error ]; then
      echo "FAIL  $name (exited 2, but without the runner's ERROR line)"
    else
      echo "FAIL  $name (exited 1, but not from the expected failed check)"
    fi
    # With ASHGATE_TRACE_DATA_FILES=1: a game data file load still unfinished at the game's first error (or at the log's
    # end, for a crash), so a crash during the data version names the file; the tail below leaves untagged lines out.
    trace=$(awk '/^ERROR:/ { exit } /^\[online\] data trace: loading / { open = $0; next } /^\[online\] data trace: / { open = "" } END { if (open != "") print open }' <<<"$log")
    [ -n "$trace" ] && echo "      (the game's data load unfinished at its first error or crash) $trace"
    # The run's own last lines and tagged warnings (a refusal's details are one), without child process lines or Godot's
    # exit-time leak lines, which would crowd them out of the tail; then every child process line (the runner caps those).
    leaks='^(ERROR|WARNING): ([0-9]+ RID allocations of type .* were leaked at exit\.$|Pages in use exist at exit in PagedAllocator: |[0-9]+ resources still in use at exit |[0-9]+ ObjectDB instances were leaked at exit |Leaked instance dependency: )'
    # The error lines were printed once above; the tail leaves them out then.
    shown='^\[scenario\] [a-z]+ [0-9]+ \| '
    [ "${shown_errors:-}" = yes ] && shown="$shown|^(ERROR|SCRIPT ERROR):"
    grep -E '^\[scenario\]|^(ERROR|SCRIPT ERROR):|^WARNING: \[' <<<"$log" | grep -vE "$shown" \
      | grep -vE "$leaks" | tail -20 | sed 's/^/      /'
    leaked=$(grep -cE "$leaks" <<<"$log")
    [ "$leaked" -gt 0 ] && echo "      ($leaked exit-time leak lines left out)"
    child_lines=$(grep -E '^\[scenario\] [a-z]+ [0-9]+ \| ' <<<"$log")
    if [ "$failed" -le "$FULL_CHILD_FAILURES" ]; then
      [ -n "$child_lines" ] && sed 's/^/      /' <<<"$child_lines"
    elif [ -n "$child_lines" ]; then
      echo "      (failure $failed: only the last $CHILD_TAIL child-process lines; the first $FULL_CHILD_FAILURES failures show them all)"
      tail -n "$CHILD_TAIL" <<<"$child_lines" | sed 's/^/      /'
    fi
    # A run cut short (timed out, or a crash such as 139) never printed its children's lines: show what was copied.
    if [ -z "$child_lines" ] && { [ "$code" -eq 124 ] || [ "$code" -ge 128 ]; }; then
      for f in "$child_dir"/*.log; do
        [ -e "$f" ] || continue
        child=$(basename "$f" .log)
        echo "      (the run ended early; the last $EARLY_TAIL lines of ${child/-/ } as copied)"
        tail -n "$EARLY_TAIL" "$f" | tr -d '\r' | sed "s/^/      [child ${child}] | /"
      done
    fi
  fi
  shown_errors=""
  rm -rf "$child_dir"
done <<<"$list"

echo "$((ran - failed)) of $ran scenarios as expected"
[ "$failed" -eq 0 ]
