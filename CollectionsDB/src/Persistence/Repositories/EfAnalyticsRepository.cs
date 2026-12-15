using System.Data;
using System.Text.Json;
using CollectionsDB.Application.Users;
using Microsoft.EntityFrameworkCore;
using SaveApp.Contracts;

namespace CollectionsDB.Persistence.Repositories;

public sealed class EfAnalyticsRepository(CollectionsDBContext db, ICurrentUser currentUser) : IAnalyticsRepository
{
    public async Task<AnalyticsRows> GetRowsAsync(string? collectionId, DateTimeOffset createdSince, DateTimeOffset recentSince)
    {
        // One snapshot, so the sections agree with each other. Read-only.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead);

        // The query filters scope every EF query below to the user.
        var scoped = collectionId is null ? db.Cards.AsNoTracking() : db.Cards.AsNoTracking().Where(c => c.CollectionId == collectionId);
        var live = scoped.Where(c => !c.IsArchived);

        var totals = await scoped
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Cards = g.Count(c => !c.IsArchived),
                Favorites = g.Count(c => c.IsFavorite && !c.IsArchived),
                Archived = g.Count(c => c.IsArchived),
            })
            .FirstOrDefaultAsync();

        var byType = await live
            .GroupBy(c => c.CardType)
            .Select(g => new TypeCount(g.Key, g.Count()))
            .ToListAsync();

        var collections = await db.Collections.AsNoTracking()
            .Select(c => new CollectionRow(c.Id, c.Title, c.Emoji, c.Ordinal))
            .ToListAsync();

        var perCollection = await live
            .GroupBy(c => c.CollectionId)
            .Select(g => new CollectionCardStats(g.Key, g.Count(), g.Count(c => c.UpdatedAt >= recentSince), g.Max(c => c.UpdatedAt)))
            .ToListAsync();

        var createdTimes = await live
            .Where(c => c.CreatedAt >= createdSince)
            .Select(c => c.CreatedAt)
            .ToListAsync();

        // Checkbox values are tiny booleans; EF can't compare jsonb to true, so they are counted here.
        var checkboxes = await live
            .Where(c => c.CardType == CardType.CHECKBOX)
            .Select(c => new { c.CollectionId, c.Value })
            .ToListAsync();
        var checklists = checkboxes
            .GroupBy(c => c.CollectionId)
            .Select(g => new ChecklistRow(g.Key, g.Count(c => c.Value is { ValueKind: JsonValueKind.True }), g.Count()))
            .ToList();

        var fieldValues = await FieldValuesAsync(collectionId ?? "");

        return new AnalyticsRows(
            totals?.Cards ?? 0, totals?.Favorites ?? 0, totals?.Archived ?? 0,
            byType, collections, perCollection, createdTimes, checklists, fieldValues);
    }

    // Raw SQL skips the EF query filters, so it filters on "UserId" itself. It reads values of KEY_VALUE and STORY
    // cards only (never IMAGE/AUDIO base64), groups them by (field, spelling, value) and keeps fields on 3+ cards.
    // The regex (and a length cap, so the float8 can't overflow) guards every cast of a string.
    private Task<List<FieldValueRow>> FieldValuesAsync(string collectionId) =>
        db.Database.SqlQuery<FieldValueRow>($$"""
            WITH k AS (
                SELECT btrim("Key") AS key, "Value" AS value
                FROM collections.cards
                WHERE "UserId" = {{currentUser.UserId}}
                  AND NOT "IsArchived"
                  AND "CardType" IN ('KEY_VALUE', 'STORY')
                  AND ({{collectionId}} = '' OR "CollectionId" = {{collectionId}})
                  AND btrim("Key") <> ''
            ), p AS (
                -- A field is a key prefix: the key without a trailing number ("Yesterday part 3", "Trip #2", "Run-4",
                -- "Room (5)"), so numbered cards group together. A key that is only a number stays whole.
                SELECT coalesce(nullif(btrim(regexp_replace(key, '[\s#._(-]*\d+\)?$', '')), ''), key) AS spelling, value
                FROM k
            ), v AS (
                SELECT lower(spelling) AS norm, spelling, value FROM p
            ), f AS (
                SELECT norm, spelling,
                       CASE
                           WHEN jsonb_typeof(value) = 'number' THEN (value #>> '{}')::float8
                           WHEN jsonb_typeof(value) = 'string'
                                AND length(value #>> '{}') <= 30
                                AND (value #>> '{}') ~ '^\s*-?\d+(\.\d+)?\s*$'
                               THEN btrim(value #>> '{}')::float8
                       END AS number,
                       left(btrim(value #>> '{}'), 100) AS text,
                       coalesce(length(btrim(value #>> '{}')) > 100, false) AS long
                FROM v
            )
            SELECT norm AS "Norm", spelling AS "Spelling", number AS "Number", text AS "Text", long AS "Long", count(*)::int AS "Count"
            -- Every key, rare ones included: AnalyticsService also groups keys that share words (WordGroups).
            FROM f
            GROUP BY norm, spelling, number, text, long
            """).ToListAsync();
}
