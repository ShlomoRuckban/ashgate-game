#!/usr/bin/env bash
# Run a command under the shared test lock (Git Bash on Windows): tools/run-locked.sh <command...>
# The lock records its owner; a waiter clears it when the owner process is gone.
LOCK=${ASHGATE_LOCK:-/d/Dev/Ashgate/.scenario-lock}
while ! mkdir "$LOCK" 2>/dev/null; do
  owner=$(cat "$LOCK/owner" 2>/dev/null)
  winpid=${owner%% *}
  if [ -n "$winpid" ] && ! tasklist //FI "PID eq $winpid" 2>/dev/null | grep -q " $winpid "; then
    echo "run-locked: clearing lock of dead owner: $owner"
    rm -f "$LOCK/owner"; rmdir "$LOCK" 2>/dev/null
    continue
  fi
  sleep 15
done
echo "$(cat /proc/$$/winpid) $(date +%H:%M:%S) $PWD" > "$LOCK/owner"
trap 'rm -f "$LOCK/owner"; rmdir "$LOCK" 2>/dev/null' EXIT
"$@"
