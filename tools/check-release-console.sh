#!/usr/bin/env bash
# Checks a release export's console (M8.8a): the online console is in it with the server's commands, and the offline
# test room's local cheats are not. Runs the export with "-- --console-commands", which prints the command lists and quits;
# its "console local" line names the cheat types and local commands found in the running assembly by reflection.
# Usage: tools/check-release-console.sh [path to Ashgate.console.exe]   (default: build/windows/Ashgate.console.exe)
#        tools/check-release-console.sh --lines <file>   checks saved output instead (for testing this script).
# Run the export through tools/run-locked.sh like any Godot run.
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
if [[ "${1:-}" == "--lines" ]]; then
  output="$(cat "$2")"
else
  exe="${1:-$root/build/windows/Ashgate.console.exe}"
  [[ -x "$exe" || -f "$exe" ]] || { echo "check-release-console: no export at $exe" >&2; exit 2; }
  output="$("$exe" --headless -- --console-commands 2>&1)" || true
fi

fail=0
line_of() { printf '%s\n' "$output" | grep -m1 "^$1" | sed "s/^$1 *//" | tr -d '\r' || true; }
window="$(line_of 'console window:')"
local_cmds="$(line_of 'console local:')"
server_cmds="$(line_of 'console server:')"

if [[ "$window" != "DevConsole" ]]; then echo "FAIL: no online console window (got '$window')"; fail=1; fi
if [[ "$local_cmds" != "none" ]]; then echo "FAIL: the local cheats are in the build: $local_cmds"; fail=1; fi
for c in help give level exp branch learn forget enhance stop kick mute unmute logs; do
  if ! [[ " $server_cmds " == *" $c "* ]]; then echo "FAIL: the server command '$c' is missing (got '$server_cmds')"; fail=1; fi
done
# Offline-only cheats never become server commands.
for c in timescale hitboxes spawn_dummy loot_seed; do
  if [[ " $server_cmds " == *" $c "* ]]; then echo "FAIL: the offline cheat '$c' is a server command"; fail=1; fi
done

if [[ $fail -ne 0 ]]; then
  printf 'check-release-console: output was:\n%s\n' "$output"
  exit 1
fi
echo "check-release-console: OK (window $window; local $local_cmds; server $server_cmds)"
