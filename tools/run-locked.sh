#!/usr/bin/env bash
# Run a command under the shared test lock (Git Bash on Windows): tools/run-locked.sh <command...>
# The lock is a folder holding its owner's PID, created in one rename so it never exists without an owner.
# A waiter clears it only when tasklist says the owner's bash.exe is gone.
main() {
  local lock=${ASHGATE_LOCK:-/d/Dev/Ashgate/.scenario-lock}
  local me; me="$(cat /proc/$$/winpid) $(date +%H:%M:%S) $PWD"
  local told=""
  while :; do
    local tmp="$lock.new.$$"
    rm -rf "$tmp"; mkdir "$tmp" && echo "$me" > "$tmp/owner"
    if mv -T "$tmp" "$lock" 2>/dev/null; then
      # A waiter that saw a dead owner may still move this lock aside; it acts within about a second.
      sleep 2
      [ "$(cat "$lock/owner" 2>/dev/null)" = "$me" ] && break
      continue
    fi
    rm -rf "$tmp"
    local owner; owner=$(cat "$lock/owner" 2>/dev/null)
    # Our own lock, put back by a waiter that had moved it aside.
    [ "$owner" = "$me" ] && break
    if owner_gone "$lock" "$owner"; then
      local stale="$lock.stale.$$"
      if mv -T "$lock" "$stale" 2>/dev/null; then
        if [ "$(cat "$stale/owner" 2>/dev/null)" = "$owner" ]; then
          echo "run-locked: cleared the lock of a dead owner: ${owner:-none}"
          rm -rf "$stale"
        else
          mv -T "$stale" "$lock" 2>/dev/null
        fi
      fi
      continue
    fi
    [ -z "$told" ] && echo "run-locked: waiting for $owner" && told=1
    sleep 15
  done
  trap 'rm -f "$lock/owner"; rmdir "$lock" 2>/dev/null' EXIT
  echo "run-locked: start head $(git rev-parse HEAD 2>/dev/null) changed-files $(git status --porcelain 2>/dev/null | wc -l)"
  "$@"
  local rc=$?
  echo "run-locked: end head $(git rev-parse HEAD 2>/dev/null) changed-files $(git status --porcelain 2>/dev/null | wc -l) exit $rc"
  return $rc
}

# True when the lock's owner is gone. Any tasklist error counts as alive.
owner_gone() {
  local lock=$1 owner=$2 winpid=${2%% *}
  if [ -z "$winpid" ]; then
    # No owner file: only an old-style lock. Treat it as dead once it is a minute old.
    [ -n "$(find "$lock" -maxdepth 0 -mmin +1 2>/dev/null)" ]
    return
  fi
  local out; out=$(MSYS_NO_PATHCONV=1 tasklist /NH /FO CSV /FI "PID eq $winpid" 2>/dev/null) || return 1
  case "$out" in
    *"\"bash.exe\",\"$winpid\""*) return 1 ;;
    *"No tasks are running"*) return 0 ;;
    *\"*) return 0 ;;   # the PID now belongs to another program
    *) return 1 ;;
  esac
}

main "$@"
exit
