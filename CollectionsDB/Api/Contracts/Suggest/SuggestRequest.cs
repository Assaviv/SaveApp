using CollectionsDB.Api.Contracts.Cards;

namespace CollectionsDB.Api.Contracts.Suggest;

/// <summary>Asks for the rest of a card's <see cref="Value"/>: a continuation when it has text, the whole value when empty.</summary>
public sealed record SuggestRequest(
    CardTypeContract CardType,
    string? Key,
    string? Value,
    SuggestCollectionContext? Collection);

public sealed record SuggestCollectionContext(string? Title, string? Description, List<SuggestExample>? Examples);

public sealed record SuggestExample(string? Key, string? Value);

public sealed record SuggestResponse(string Text);
