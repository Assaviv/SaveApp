using CollectionsDB.Domain.Cards;
using SaveApp.Contracts;

namespace CollectionsDB.Domain.Collections;

public class Collection
{
    public required string Id { get; set; }
    
    public string UserId { get; set; } = null!;

    public string Title { get; set; } = null!;

    public string Description { get; set; } = null!;

    // TODO: work on depcrication of this field, support images instead?
    public string Emoji { get; set; } = "📚";

    // The generated enum (contracts/schemas/collection.yaml). Set by the server only (EnsureInbox), never
    // taken from a client request. INBOX: exactly one per user, holds "orphan" cards until they are moved.
    public CollectionKind Kind { get; set; } = CollectionKind.NORMAL;

    // Per-user change counter, set by a Postgres trigger on every write. Read-only for the app.
    public long Version { get; set; }

    // Insertion order (identity column), set by Postgres. Every device sorts collections by it.
    public long Ordinal { get; set; }

    // When it was created: the client's time if it sent one that isn't in the future (offline creates and
    // replays keep the device time), else the DB default now(). Updates never change it.
    public DateTimeOffset CreatedAt { get; set; }

    // Last write, set by the same Postgres trigger as Version (so moves and ExecuteUpdate count). Read-only for the app.
    public DateTimeOffset UpdatedAt { get; set; }

    public List<Card> Cards { get; set; } = new List<Card>()!; 
}
