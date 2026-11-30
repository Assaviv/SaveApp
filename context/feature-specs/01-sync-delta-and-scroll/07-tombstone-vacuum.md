# 07 – Tombstone vacuum (deferred)

## Goal
Keep `tombstones` from growing forever. Old tombstones are deleted, and a client whose watermark is older than the oldest kept tombstone is told to reset instead of silently missing deletes.

## Implementation
1. Add `purged_before bigint not null default 0` to `user_versions`.
2. Add a purge job (an `IHostedService` on a daily timer). For each user it deletes tombstones older than N days (config `Sync:TombstoneRetentionDays`, default 90) and sets `purged_before` to the highest version it deleted.
3. In `changes`: if `since < purged_before`, answer `reset: true`, the same as `since=0`.
4. Client: no change. Reset handling already exists from 06.

## Scope Limits
- Don't purge or compact live card or collection rows.
- Don't change the reset contract.
- Don't run Postgres `VACUUM` by hand. Autovacuum handles table bloat.

## Dependencies
- Sub-feature 06.

## Check When Done
- [ ] With retention set to 0, the job deletes all tombstones and sets `purged_before`.
- [ ] A client whose watermark is older than `purged_before` gets a reset and ends up matching the server.
- [ ] A client whose watermark is newer gets normal deltas.
- [ ] Remove the `shortcut:` comment that marks the purge as missing.
- [ ] `CollectionsDB/README.md` and CLAUDE.md are updated.
