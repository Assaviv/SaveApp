using Pgvector;

namespace SaveApp.Search.Embeddings;

/// <summary>
/// One embedding per card, stored without the card's text. A deleted card
/// keeps an emptied row, so a late older event can't bring it back.
/// </summary>
public class CardEmbedding
{
    public string CardId { get; set; } = "";
    public string UserId { get; set; } = "";
    public long Version { get; set; }
    public Vector? Embedding { get; set; }
    public byte[]? TextHash { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}
