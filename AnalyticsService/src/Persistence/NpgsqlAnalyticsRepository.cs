using System.Data;
using Npgsql;
using SaveApp.Analytics.Api;
using SaveApp.Contracts;

namespace SaveApp.Analytics.Persistence;

/// <summary>
/// Reads CollectionsService data through its user-scoped read views (<c>collections_read.*_v1</c>), never its tables.
/// Each view keeps only the rows of <c>app.user_id</c>, which every transaction here sets first, so no query filters
/// on the user itself. The login role (<c>analytics_service</c>) can SELECT the views and nothing else in that schema.
/// </summary>
public sealed class NpgsqlAnalyticsRepository(NpgsqlDataSource dataSource, ICurrentUser currentUser) : IAnalyticsRepository
{
    // Cards in scope that aren't archived. @cid = '' means every collection.
    private const string Live = "FROM collections_read.cards_v1 WHERE NOT is_archived AND (@cid = '' OR collection_id = @cid)";

    public async Task<bool> CollectionExistsAsync(string collectionId)
    {
        await using var session = await BeginAsync();
        return await session.ScalarAsync<bool>(
            "SELECT EXISTS (SELECT 1 FROM collections_read.collections_v1 WHERE id = @cid)", collectionId);
    }

    public async Task<AnalyticsRows> GetRowsAsync(string? collectionId, DateTimeOffset createdSince, DateTimeOffset recentSince)
    {
        // One snapshot, so the sections agree with each other.
        await using var session = await BeginAsync();
        var cid = collectionId ?? "";

        var totals = (await session.ListAsync("""
            SELECT count(*) FILTER (WHERE NOT is_archived)::int,
                   count(*) FILTER (WHERE is_favorite AND NOT is_archived)::int,
                   count(*) FILTER (WHERE is_archived)::int
            FROM collections_read.cards_v1 WHERE (@cid = '' OR collection_id = @cid)
            """, cid, r => (Cards: r.GetInt32(0), Favorites: r.GetInt32(1), Archived: r.GetInt32(2)))).Single();

        // A card type this build doesn't know yet (a newer CollectionsService) is left out of the mix.
        var byType = (await session.ListAsync($"SELECT card_type, count(*)::int {Live} GROUP BY card_type", cid,
                r => (Type: Enum.TryParse<CardType>(r.GetString(0), out var t) ? t : (CardType?)null, Count: r.GetInt32(1))))
            .Where(t => t.Type is not null)
            .Select(t => new TypeCount(t.Type!.Value, t.Count))
            .ToList();

        var collections = await session.ListAsync("SELECT id, title, emoji, ordinal FROM collections_read.collections_v1", cid,
            r => new CollectionRow(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(3)));

        var perCollection = await session.ListAsync($"""
            SELECT collection_id, count(*)::int, count(*) FILTER (WHERE updated_at >= @recent)::int, max(updated_at)
            {Live} GROUP BY collection_id
            """, cid, r => new CollectionCardStats(r.GetString(0), r.GetInt32(1), r.GetInt32(2), r.GetFieldValue<DateTimeOffset>(3)),
            ("recent", recentSince));

        var createdTimes = await session.ListAsync($"SELECT created_at {Live} AND created_at >= @since", cid,
            r => r.GetFieldValue<DateTimeOffset>(0), ("since", createdSince));

        var checklists = await session.ListAsync($"""
            SELECT collection_id, count(*) FILTER (WHERE value = 'true'::jsonb)::int, count(*)::int
            {Live} AND card_type = 'CHECKBOX' GROUP BY collection_id
            """, cid, r => new ChecklistRow(r.GetString(0), r.GetInt32(1), r.GetInt32(2)));

        var fieldValues = await session.ListAsync(FieldValuesSql, cid,
            r => new FieldValueRow(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetDouble(2),
                r.IsDBNull(3) ? null : r.GetString(3), r.GetBoolean(4), r.GetInt32(5)));

        return new AnalyticsRows(
            totals.Cards, totals.Favorites, totals.Archived,
            byType, collections, perCollection, createdTimes, checklists, fieldValues);
    }

    // Values of KEY_VALUE and STORY cards only (the view has no IMAGE/AUDIO values anyway), grouped by
    // (field, spelling, value). The regex (and a length cap, so the float8 can't overflow) guards every cast of a string.
    private const string FieldValuesSql = $$"""
        WITH k AS (
            SELECT btrim(key) AS key, value
            {{Live}}
              AND card_type IN ('KEY_VALUE', 'STORY')
              AND btrim(key) <> ''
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
        -- Every key, rare ones included: AnalyticsService also groups keys that share words (WordGroups).
        SELECT norm, spelling, number, text, long, count(*)::int
        FROM f
        GROUP BY norm, spelling, number, text, long
        """;

    /// <summary>A read-only REPEATABLE READ transaction acting as the current user (app.user_id, local to it).</summary>
    private async Task<Session> BeginAsync()
    {
        var userId = currentUser.Id ?? throw new UnauthorizedAccessException("No user id on the request.");
        var connection = await dataSource.OpenConnectionAsync();
        try
        {
            var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead);
            await using (var readOnly = new NpgsqlCommand("SET TRANSACTION READ ONLY", connection, transaction))
                await readOnly.ExecuteNonQueryAsync();
            await using (var setUser = new NpgsqlCommand("SELECT set_config('app.user_id', @uid, true)", connection, transaction))
            {
                setUser.Parameters.AddWithValue("uid", userId);
                await setUser.ExecuteNonQueryAsync();
            }

            return new Session(connection, transaction);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private sealed class Session(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        public async Task<T> ScalarAsync<T>(string sql, string cid)
        {
            await using var command = Command(sql, cid, []);
            return (T)(await command.ExecuteScalarAsync())!;
        }

        public async Task<List<T>> ListAsync<T>(string sql, string cid, Func<NpgsqlDataReader, T> read, params (string Name, object Value)[] parameters)
        {
            await using var command = Command(sql, cid, parameters);
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<T>();
            while (await reader.ReadAsync()) rows.Add(read(reader));
            return rows;
        }

        private NpgsqlCommand Command(string sql, string cid, (string Name, object Value)[] parameters)
        {
            var command = new NpgsqlCommand(sql, connection, transaction);
            if (sql.Contains("@cid")) command.Parameters.AddWithValue("cid", cid);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
            return command;
        }

        public async ValueTask DisposeAsync()
        {
            await transaction.DisposeAsync(); // rolls back: nothing was written
            await connection.DisposeAsync();
        }
    }
}
