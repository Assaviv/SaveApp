#!/usr/bin/env bash
# Fails when an API contract in the working tree breaks clients of the one at <base-ref>
# (removed or renamed fields, endpoints, enum values, a field turned required, ...).
# Warnings fail too: oasdiff only warns about a removed request field, which old apps and the outbox still send.
# Runs oasdiff in Docker, nothing to install. Run before opening a PR:
#   scripts/check-breaking.sh feat/shared-schemas      # or origin/main, once main has contracts/
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
base_ref="${1:?usage: scripts/check-breaking.sh <base-ref>}"

base="$(mktemp -d)"
trap 'rm -rf "$base"' EXIT
# The whole contracts/ folder, so the relative $refs to schemas/*.yaml resolve.
git -C "$root" cat-file -e "$base_ref:contracts" 2>/dev/null \
  || { echo "$base_ref has no contracts/ folder, nothing to compare." >&2; exit 2; }
git -C "$root" archive "$base_ref" contracts | tar -x -C "$base"

status=0
for spec in "$root"/contracts/*-api.yaml; do
  name="$(basename "$spec")"
  if [[ ! -f "$base/contracts/$name" ]]; then echo "== $name: new, nothing to compare"; continue; fi
  echo "== $name vs $base_ref"
  docker run --rm -v "$base:/base:ro" -v "$root:/w:ro" tufin/oasdiff \
    breaking --fail-on WARN "/base/contracts/$name" "/w/contracts/$name" || status=1
done
exit "$status"
