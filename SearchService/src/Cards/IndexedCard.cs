using Pgvector;
using SaveApp.Contracts;

namespace SaveApp.Search.Cards;

/// <summary>One row of <c>search.cards</c>: a card with its vector, or the tombstone of a deleted card.</summary>
public sealed class IndexedCard
{
    public string UserId { get; init; } = "";
    public string CardId { get; init; } = "";

    /// <summary>The last applied event version. An event with the same or an older one is ignored.</summary>
    public long Version { get; init; }

    /// <summary>The card as the event carried it (no uploaded media). Null for a tombstone.</summary>
    public CardResponse? Card { get; init; }

    /// <summary>The vector of <see cref="CardText.For"/> of <see cref="Card"/>. Null for a tombstone.</summary>
    public Vector? Embedding { get; init; }

    /// <summary>When the tombstone was stored. Null for a card.</summary>
    public DateTimeOffset? DeletedAt { get; init; }
}
