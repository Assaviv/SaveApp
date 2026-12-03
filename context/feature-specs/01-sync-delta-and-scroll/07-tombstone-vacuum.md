# 07 – Tombstone vacuum

## Goal
Keep `tombstones` from growing forever. Old tombstones are deleted, and a client whose watermark is older than the newest purged tombstone is told to reset instead of silently missing deletes.

## Implementation
1. Schema, changed in place in the one squashed `InitialCreate` migration (no new migration, dev DBs are reset):
   - `tombstones.deleted_at timestamptz NOT NULL DEFAULT now()` (`Tombstone.DeletedAt`, DB-generated; the triggers don't set it).
   - `user_versions.purged_before bigint NOT NULL DEFAULT 0` (raw SQL, in the `CREATE TABLE user_versions` statement).
2. `TombstonePurgeService`: a `BackgroundService` with a `PeriodicTimer`. It runs shortly after startup and then every `Sync:TombstonePurgeInterval` (default 1 day), in its own DI scope, logs the number of purged rows and logs (never rethrows) failures.
3. `ISyncRepository.PurgeTombstonesAsync(retentionDays)`: one set-based raw SQL statement for all users (a system job with no current user, so it bypasses the query filters on purpose). A data-modifying CTE deletes tombstones with `deleted_at <= now() - retentionDays` (`Sync:TombstoneRetentionDays`, default 90; with 0 every tombstone goes) and raises each affected user's `purged_before` to `GREATEST(purged_before, max deleted version)`.
4. In `changes`: `purged_before` is read with the counter, inside the same `REPEATABLE READ` transaction. `since > 0 && since < purged_before` gets the same answer as `since=0` (`reset: true`, every collection, no cards or deletions). `since >= purged_before` gets normal deltas: purge only removes versions ≤ `purged_before`, so every tombstone with version > `since` is still there.
5. Client: no change. Reset handling already exists from 06.

## Scope Limits
- Don't purge or compact live card or collection rows.
- Don't change the reset contract.
- Don't run Postgres `VACUUM` by hand. Autovacuum handles table bloat.

## Dependencies
- Sub-feature 06.

## Check When Done
- [x] With retention set to 0, the job deletes all tombstones and sets `purged_before`.
- [x] A client whose watermark is older than `purged_before` gets a reset and ends up matching the server.
- [x] A client whose watermark is newer gets normal deltas.
- [x] `CollectionsDB/README.md` and CLAUDE.md are updated.
