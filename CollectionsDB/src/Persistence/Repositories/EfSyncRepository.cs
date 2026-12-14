using System.Data;
using CollectionsDB.Application.Users;
using Microsoft.EntityFrameworkCore;

namespace CollectionsDB.Persistence.Repositories;

public sealed class EfSyncRepository(CollectionsDBContext db, ICurrentUser currentUser) : ISyncRepository
{
    public async Task<ChangeRows> GetChangesAsync(long since, int limit)
    {
        // One snapshot for every read below (commits happen in version order, so it is a clean watermark).
        // Any query added to this endpoint must stay inside this transaction.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead);

        // user_versions is not an EF entity, so no query filter scopes it: the user id is passed explicitly.
        // The aggregate always returns one row, so a user with no counter yet reads 0 / 0.
        var counter = await db.Database
            .SqlQuery<UserCounter>($"""
                SELECT COALESCE(max(version), 0) AS "Version", COALESCE(max(purged_before), 0) AS "PurgedBefore"
                FROM collections.user_versions WHERE user_id = {currentUser.UserId}
                """)
            .SingleAsync();
        var currentVersion = counter.Version;

        // Below purged_before some deletions are gone, so a delta could miss them: answer with a reset instead.
        if (since == 0 || since < counter.PurgedBefore)
        {
            var all = await db.Collections.AsNoTracking().OrderBy(c => c.Ordinal).ToListAsync();
            return new ChangeRows(currentVersion, true, all, [], []);
        }

        var take = limit + 1;
        var collections = await db.Collections.AsNoTracking()
            .Where(c => c.Version > since).OrderBy(c => c.Version).Take(take).ToListAsync();
        var cards = await db.Cards.AsNoTracking()
            .Where(c => c.Version > since).OrderBy(c => c.Version).Take(take).ToListAsync();
        var tombstones = await db.Tombstones.AsNoTracking()
            .Where(t => t.Version > since).OrderBy(t => t.Version).Take(take).ToListAsync();

        return new ChangeRows(currentVersion, false, collections, cards, tombstones);
    }

    public async Task<int> PurgeTombstonesAsync(int retentionDays, CancellationToken cancellationToken)
    {
        // Raw SQL on purpose: a system job with no current user, so it bypasses the per-user query filters and
        // purges every user in one set-based statement (user_versions is not an EF entity anyway).
        // `<=` so that retention 0 also purges rows written this second. ToListAsync, not SingleAsync, so EF
        // doesn't wrap the data-modifying WITH in a subquery (Postgres rejects that).
        var counts = await db.Database.SqlQuery<int>($"""
            WITH purged AS (
                DELETE FROM collections.tombstones
                WHERE deleted_at <= now() - make_interval(days => {retentionDays})
                RETURNING "UserId", version),
            raised AS (
                UPDATE collections.user_versions u SET purged_before = GREATEST(u.purged_before, p.max_version)
                FROM (SELECT "UserId", max(version) AS max_version FROM purged GROUP BY "UserId") p
                WHERE u.user_id = p."UserId")
            SELECT count(*)::int AS "Value" FROM purged
            """).ToListAsync(cancellationToken);
        return counts.Single();
    }

    private sealed record UserCounter(long Version, long PurgedBefore);
}
