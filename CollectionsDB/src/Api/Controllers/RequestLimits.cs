using CollectionsDB.Domain.Cards;
using SaveApp.Contracts;

namespace CollectionsDB.Controllers;

/// <summary>
/// What a write request may hold, so its event always fits Kafka's 1 MB: ids and text travel whole.
/// Each method returns the reason for a 400, or null when the request is fine.
/// </summary>
public static class RequestLimits
{
    /// <summary>Ids are GUIDs made by the client.</summary>
    public const int IdLength = 36;

    private static readonly string TextTooLong = $"The text is too long: at most {CardText.MaxLength} characters";

    // Exactly: the routes only match 36 characters, so any other collection could never be opened or deleted.
    // The generated class doesn't check the contract's minLength / maxLength.
    public static string? Error(CreateCollectionRequest request) =>
        request.Id?.Length != IdLength ? $"The collection id must be {IdLength} characters"
        : TextError(request.Title, request.Description, request.Emoji);

    public static string? Error(UpdateCollectionRequest request) =>
        TextError(request.Title, request.Description, request.Emoji);

    /// <summary>The card as mapped from the request: a missing id already became a new GUID.</summary>
    public static string? Error(Card card) =>
        card.Id.Length > IdLength ? $"The card id is too long: at most {IdLength} characters"
        : CardText.Length(card) > CardText.MaxLength ? TextTooLong
        : null;

    // Collections share the cards' limit: the clients cap titles and descriptions far below it.
    private static string? TextError(params string?[] texts) =>
        texts.Sum(t => (long)(t?.Length ?? 0)) > CardText.MaxLength ? TextTooLong : null;
}
