using Pgvector;

namespace SaveApp.Search.Cards;

/// <summary>
/// One row of <c>search.card_embeddings</c>: a card's vector. The card itself stays in CollectionsService, and a foreign key
/// deletes the vector with it.
/// </summary>
public sealed class CardEmbedding
{
    public string CardId { get; init; } = "";
    public string UserId { get; init; } = "";

    /// <summary>The last applied event version. An event with the same or an older one is ignored.</summary>
    public long Version { get; init; }

    /// <summary>The vector of the card's <see cref="CardText.For"/>.</summary>
    public required Vector Embedding { get; init; }

    /// <summary><see cref="CardText.Hash"/> of the embedded text: the same hash keeps the vector.</summary>
    public required byte[] TextHash { get; init; }
}

/// <summary>CollectionsService's <c>collections.cards</c>, only as the target of the foreign key. This service can't read it.</summary>
public sealed class CollectionsCard
{
    public string Id { get; init; } = "";
}
