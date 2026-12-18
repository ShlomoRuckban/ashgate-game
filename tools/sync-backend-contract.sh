#!/usr/bin/env bash
# Refreshes contract/backend-openapi-v1.json from ashgate-backend's committed contract/openapi.json,
# and records the backend commit it came from in contract/backend-openapi-v1.source.
# Usage: tools/sync-backend-contract.sh [ref]   (default ref: dev). Needs the GitHub CLI (gh), signed in.
set -euo pipefail

ref="${1:-dev}"
repo="ShlomoRuckban/ashgate-backend"
root="$(cd "$(dirname "$0")/.." && pwd)"
out="$root/contract/backend-openapi-v1.json"
source_file="$root/contract/backend-openapi-v1.source"

sha="$(gh api "repos/$repo/commits/$ref" --jq .sha)"
tmp="$(mktemp)"
trap 'rm -f "$tmp"' EXIT
# Fetched at the resolved commit, so the file and the recorded sha always match.
gh api -H "Accept: application/vnd.github.raw" "repos/$repo/contents/contract/openapi.json?ref=$sha" > "$tmp"

if ! head -c 1 "$tmp" | grep -q '{'; then
  echo "sync-backend-contract: the fetched file is not a JSON object; nothing changed." >&2
  exit 1
fi

mv "$tmp" "$out"
printf '%s %s\n' "$repo" "$sha" > "$source_file"
echo "contract/backend-openapi-v1.json <- $repo $ref ($sha)"
