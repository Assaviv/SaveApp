namespace CollectionsDB.Domain.Sync;

/// <summary>
/// Log entry for a deleted card or collection. Written only by the AFTER DELETE trigger
/// (raw SQL in the InitialCreate migration), never by the app.
/// </summary>
public class Tombstone
{
    public long Id { get; set; }

    // "card" or "collection".
    public string Kind { get; set; } = "";

    public string EntityId { get; set; } = "";

    // Set for cards only.
    public string? CollectionId { get; set; }

    public long Version { get; set; }

    // Set by the database; the purge job deletes tombstones older than the retention period.
    public DateTime DeletedAt { get; set; }
}
