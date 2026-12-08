#!/usr/bin/env bash
# Fails when the live collections_read views differ from contracts/db/collections_read.yaml
# (column names, order or Postgres types). Needs a running DB where CollectionsService has started once.
# There is no psql on the host by default, so pass the whole psql command (any role that can see the schema):
#   PSQL="docker exec -i <postgres container> psql -U postgres -d collections" scripts/check-db-contracts.sh
#   (Aspire's container needs its password: docker exec -i -e PGPASSWORD=<pw> ... psql -h localhost ...)
# or psql args, if psql is installed:  scripts/check-db-contracts.sh -h localhost -p 5432 -U postgres -d collections
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
contract="$root/contracts/db/collections_read.yaml"
[[ -n "${PSQL:-}" || $# -gt 0 ]] || { echo 'Pass PSQL="<psql command>" or psql args (see the header).' >&2; exit 2; }

schema="$(awk '/^schema:/ {print $2}' "$contract")"

# "view column type" lines, in contract order.
expected="$(awk '
  /^views:/ { in_views = 1; next }
  in_views && /^  [a-z0-9_]+:$/ { view = $1; sub(":", "", view); next }
  in_views && /^      [a-z0-9_]+:$/ { col = $1; sub(":", "", col); next }
  in_views && /^        x-pg-type:/ { print view, col, $2 }
' "$contract")"

if [[ -n "${PSQL:-}" ]]; then read -ra cmd <<<"$PSQL"; else cmd=(psql "$@"); fi
actual="$("${cmd[@]}" -X -w -At -F ' ' -c "
  SELECT table_name, column_name, data_type FROM information_schema.columns
  WHERE table_schema = '$schema' ORDER BY ordinal_position")"

# Views by name (stable sort keeps the column order).
if diff -u --label "contract ($contract)" --label "live DB (schema $schema)" \
    <(LC_ALL=C sort -s -k1,1 <<<"$expected") <(LC_ALL=C sort -s -k1,1 <<<"$actual"); then
  echo "OK: $schema views match $contract"
else
  echo "FAIL: $schema views differ from $contract" >&2
  exit 1
fi
