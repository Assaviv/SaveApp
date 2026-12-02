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
        var currentVersion = await db.Database
            .SqlQuery<long>($"""SELECT COALESCE((SELECT version FROM user_versions WHERE user_id = {currentUser.UserId}), 0) AS "Value" """)
            .SingleAsync();

        if (since == 0)
        {
            var all = await db.Collections.AsNoTracking().OrderBy(c => EF.Property<long>(c, "Ordinal")).ToListAsync();
            return new ChangeRows(currentVersion, all, [], []);
        }

        var take = limit + 1;
        var collections = await db.Collections.AsNoTracking()
            .Where(c => c.Version > since).OrderBy(c => c.Version).Take(take).ToListAsync();
        var cards = await db.Cards.AsNoTracking()
            .Where(c => c.Version > since).OrderBy(c => c.Version).Take(take).ToListAsync();
        var tombstones = await db.Tombstones.AsNoTracking()
            .Where(t => t.Version > since).OrderBy(t => t.Version).Take(take).ToListAsync();

        return new ChangeRows(currentVersion, collections, cards, tombstones);
    }
}
