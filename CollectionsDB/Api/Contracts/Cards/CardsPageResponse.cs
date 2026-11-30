namespace CollectionsDB.Api.Contracts.Cards;

public sealed record CardsPageResponse(
    List<CardResponse> Cards,
    bool HasMore);
