#!/usr/bin/env bash
# Run a command under the shared test lock (Git Bash on Windows): tools/run-locked.sh <command...>
# The lock is a folder holding an owner file (the Windows PIDs of this script and of its command), created in
# one rename so it never exists without an owner. A waiter clears it only when both PIDs are gone.
LOCK=${ASHGATE_LOCK:-/d/Dev/Ashgate/.scenario-lock}
WAIT_MIN=${ASHGATE_LOCK_WAIT_MIN:-60}
ME=""
CHILD=""
CHILDWIN=""

main() {
  mkdir -p "$(dirname "$LOCK")" || exit 1
  local self; self=$(cat /proc/$$/winpid)
  ME="$self - $(date +%H:%M:%S) $PWD"
  local told="" started=$SECONDS
  trap release EXIT
  trap 'stop_command; exit 130' INT
  trap 'stop_command; exit 143' TERM
  while :; do
    if (( SECONDS - started > WAIT_MIN * 60 )); then
      echo "run-locked: ERROR: waited over $WAIT_MIN min for the lock held by: $(cat "$LOCK/owner" 2>/dev/null)" >&2
      exit 75
    fi
    local tmp="$LOCK.new.$$"
    rm -rf "$tmp"; mkdir "$tmp" && echo "$ME" > "$tmp/owner"
    if mv -T "$tmp" "$LOCK" 2>/dev/null; then
      # A waiter that saw a dead owner just before may still move this lock aside: give it time, then re-check.
      sleep 5
      [ "$(cat "$LOCK/owner" 2>/dev/null)" = "$ME" ] && break
      continue
    fi
    rm -rf "$tmp"
    local owner; owner=$(cat "$LOCK/owner" 2>/dev/null)
    # Our own lock, put back by a waiter that had moved it aside.
    [ -n "$owner" ] && [ "$owner" = "$ME" ] && break
    if [ -n "$owner" ] && owner_gone "$owner"; then
      local stale="$LOCK.stale.$$"
      if mv -T "$LOCK" "$stale" 2>/dev/null; then
        if [ "$(cat "$stale/owner" 2>/dev/null)" = "$owner" ]; then
          echo "run-locked: cleared the lock of a dead owner: $owner"
          rm -rf "$stale"
          continue
        fi
        mv -T "$stale" "$LOCK" 2>/dev/null || echo "run-locked: could not put back a live lock, left at $stale" >&2
      fi
    fi
    if [ -z "$owner" ]; then sleep 1; continue; fi   # caught between a release and a new owner
    [ -z "$told" ] && echo "run-locked: waiting for $owner" && told=1
    sleep 15
  done
  echo "run-locked: start head $(git rev-parse HEAD 2>/dev/null) changed-files $(git status --porcelain 2>/dev/null | wc -l)"
  "$@" &
  CHILD=$!
  CHILDWIN=$(cat /proc/$CHILD/winpid 2>/dev/null || echo -)
  local updated="$self $CHILDWIN ${ME#* - }"
  echo "$updated" > "$LOCK/owner" && ME=$updated
  wait "$CHILD"
  local rc=$?
  CHILD="" CHILDWIN=""
  echo "run-locked: end head $(git rev-parse HEAD 2>/dev/null) changed-files $(git status --porcelain 2>/dev/null | wc -l) exit $rc"
  return $rc
}

# Stop the command and every process it started (a Godot under run-scenarios.sh, for example).
stop_command() {
  [ -n "$CHILDWIN" ] && [ "$CHILDWIN" != "-" ] && MSYS_NO_PATHCONV=1 taskkill /T /F /PID "$CHILDWIN" >/dev/null 2>&1
  [ -n "$CHILD" ] && kill "$CHILD" 2>/dev/null
  return 0
}

# Remove the lock only while it is still ours.
release() {
  [ -n "$ME" ] && [ "$(cat "$LOCK/owner" 2>/dev/null)" = "$ME" ] && rm -f "$LOCK/owner" && rmdir "$LOCK" 2>/dev/null
  return 0
}

# True when neither PID in the owner line is alive. Any tasklist error counts as alive.
owner_gone() {
  local self child out
  read -r self child _ <<< "$1"
  out=$(MSYS_NO_PATHCONV=1 tasklist /NH /FO CSV /FI "PID eq $self" 2>/dev/null) || return 1
  case "$out" in
    *"\"bash.exe\",\"$self\""*|*"\"sh.exe\",\"$self\""*) return 1 ;;
    *"No tasks are running"*|*\"*) ;;   # gone, or the PID now belongs to another program
    *) return 1 ;;
  esac
  [ "$child" = "-" ] && return 0
  out=$(MSYS_NO_PATHCONV=1 tasklist /NH /FO CSV /FI "PID eq $child" 2>/dev/null) || return 1
  case "$out" in
    *"No tasks are running"*) return 0 ;;
    *) return 1 ;;
  esac
}

main "$@"
exit
