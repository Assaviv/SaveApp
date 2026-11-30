# 01 – Version counter + tombstones (backend DB)

## Goal
Every insert or update of a card or collection gets a per-user, strictly increasing `version`, and every delete leaves a tombstone with its own version. Together these let a client ask "what changed since V?". Commit order must match version order, so a reader never sees version 11 before version 10.

## Implementation
1. Add `version bigint not null default 0` to `collections` and `cards`. Map it in `CollectionsDBContext` as read-only for EF (`ValueGeneratedOnAddOrUpdate`), so EF never writes it.
2. Add table `user_versions(user_id text PK, version bigint not null)`. It is not an EF entity, only migration SQL.
3. Add a trigger function `next_user_version(user_id)`: `INSERT … VALUES (user_id, 1) ON CONFLICT (user_id) DO UPDATE SET version = user_versions.version + 1 RETURNING version`. The row lock it takes serializes one user's writes until commit. That is what makes commit order equal version order.
4. Add a `BEFORE INSERT OR UPDATE` row trigger on `collections` and `cards` that sets `NEW.version := next_user_version(NEW."UserId")`.
5. Add a `Tombstone` entity → table `tombstones(id bigserial PK, "UserId" text, kind text ('card'|'collection'), entity_id text, collection_id text null, version bigint)`. Give it the same per-user query filter as the other tables.
6. Add an `AFTER DELETE` row trigger on `collections` and `cards` that inserts a tombstone with `next_user_version(OLD."UserId")`. Postgres fires row triggers on cascaded deletes too, so a deleted collection also logs a tombstone for each of its cards.
7. Add indexes on `(UserId, version)` for `collections`, `cards` and `tombstones`.
8. Fold all of this into the single `InitialCreate` migration (no production: the repo keeps one squashed migration and never adds new ones). Regenerate it (`dotnet ef migrations remove`, then `dotnet ef migrations add InitialCreate -o Persistence/Migrations`), then append the trigger SQL with `migrationBuilder.Sql` at the end of `Up`, and drop it at the start of `Down`.
9. Expose `Version` on the `Collection` and `Card` domain models.

## Scope Limits
- Don't add endpoints or change contracts (that's 02 and 03).
- Don't change any repository delete method. Real deletes and cascades stay as they are.
- Don't add a soft-delete column or query filter.
- Don't purge tombstones (that's 07).
- Don't bypass the per-user filters (no bare `IgnoreQueryFilters()`).

## Dependencies
None.

## Check When Done
- [x] A fresh database gets the full schema from the one `InitialCreate`: `__EFMigrationsHistory` has only that row, and `\d cards` shows the triggers.
- [x] Create a collection, then a card, then edit the card: versions are 1, 2, 3, read with `SELECT … ORDER BY version`.
- [x] Moving a card bumps only that card. `ExecuteUpdateAsync` paths bump too (the trigger catches them). (Checked with a plain SQL `UPDATE`, which is what `ExecuteUpdateAsync` emits.)
- [x] Deleting a collection with 2 cards removes the cards and their embeddings (the cascade worked) and writes 3 tombstones with new versions.
- [x] Two users' counters are independent.
- [x] `CollectionsDB/README.md` and CLAUDE.md document the counter, both triggers, and the gotcha that the triggers are invisible to EF.
