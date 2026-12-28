using SaveApp.Contracts;
using CollectionsDB.Api.Mapping;
using CollectionsDB.Application.Collections;
using CollectionsDB.Domain.Cards;
using Microsoft.AspNetCore.Mvc;

namespace CollectionsDB.Controllers;

[ApiController]
[Route("api/[controller]")]
public class CollectionsController : ControllerBase
{
    // Clients send GUIDs (36). An event carries the id whole, so a huge one would make an event Kafka refuses.
    private const int MaxIdLength = 100;

    private static readonly string TextTooLong = $"The text is too long: at most {CardText.MaxLength} characters";

    private readonly ICollectionsService _collectionsService;

    public CollectionsController(ICollectionsService collectionsService)
    {
        _collectionsService = collectionsService;
    }

    // There is no list endpoint: clients get collection metadata from GET api/Sync/changes.
    [HttpGet("{id:length(36)}")]
    public async Task<ActionResult<CollectionResponse>> Get(string id)
    {
        var collection = await _collectionsService.GetCollectionAsync(id);

        if (collection is null)
        {
            return NotFound();
        }

        return collection.ToResponse();
    }

    [HttpPost]
    public async Task<IActionResult> Post(CreateCollectionRequest request)
    {
        if (request.Id.Length > MaxIdLength)
        {
            return BadRequest("The collection id is too long");
        }

        if (IsTooLong(request.Title, request.Description, request.Emoji))
        {
            return BadRequest(TextTooLong);
        }

        var newCollection = request.ToDomain();

        await _collectionsService.CreateCollectionAsync(newCollection);

        return CreatedAtAction(nameof(Get), new { id = newCollection.Id }, newCollection.ToResponse());
    }

    [HttpPut("{id:length(36)}")]
    public async Task<IActionResult> Update(string id, UpdateCollectionRequest request)
    {
        if (IsTooLong(request.Title, request.Description, request.Emoji))
        {
            return BadRequest(TextTooLong);
        }

        return await _collectionsService.UpdateCollectionAsync(id, request.Title, request.Description, request.Emoji)
            ? NoContent()
            : NotFound();
    }

    [HttpDelete("{id:length(36)}")]
    public async Task<IActionResult> Delete(string id)
    {
        var collection = await _collectionsService.GetCollectionAsync(id);

        if (collection is null)
        {
            return NotFound();
        }

        // The inbox can't be deleted. Answer 204 anyway: the client's offline outbox retries
        // failed requests forever, and its next sync brings the inbox back.
        await _collectionsService.RemoveCollectionAsync(id);

        return NoContent();
    }

    [HttpPost("{id:length(36)}/Cards")]
    public async Task<IActionResult> InsertCardIntoCollection(string id, CardRequest request)
    {
        if (request is null)
        {
            return BadRequest("The card was not inserted, card is null");
        }

        if (request.Id?.Length > MaxIdLength)
        {
            return BadRequest("The card id is too long");
        }

        var newCard = request.ToDomain();
        if (CardText.Length(newCard) > CardText.MaxLength)
        {
            return BadRequest(TextTooLong);
        }

        await _collectionsService.CreateCardAsync(id, newCard);

        return CreatedAtAction(nameof(Get), new { id }, newCard.ToResponse());
    }

    [HttpDelete("{id:length(36)}/Cards")]
    public async Task<IActionResult> DeleteCardFromCollection([FromRoute] string id, [FromBody] DeleteCardRequest cardId)
    {
        await _collectionsService.DeleteCardAsync(id, cardId.CardId);
        return Ok();
    }

    // {id} is the target collection. The card keeps its id (and its embedding).
    // Moves a card to collection {id} at the rank the client picked. A move within the same collection
    // is a reorder. Idempotent (same target + rank), so outbox retries are safe.
    [HttpPost("{id:length(36)}/Cards/{cardId}/move")]
    public async Task<IActionResult> MoveCard([FromRoute] string id, [FromRoute] string cardId, [FromBody] MoveCardRequest request) =>
        await _collectionsService.MoveCardAsync(cardId, id, request.Rank) ? Ok() : NotFound();

    // Updates a card's content. Its rank is kept; reordering goes through …/move.
    [HttpPut("{id:length(36)}/Cards")]
    public async Task<IActionResult> UpdateCardInCollection([FromRoute] string id, [FromBody] CardRequest request)
    {
        var card = request.ToDomain();
        if (CardText.Length(card) > CardText.MaxLength)
        {
            return BadRequest(TextTooLong);
        }

        return await _collectionsService.UpdateCardAsync(id, card) ? Ok() : NotFound();
    }

    // Collections share the cards' limit: the clients cap titles and descriptions far below it.
    private static bool IsTooLong(params string?[] texts) => texts.Sum(t => (long)(t?.Length ?? 0)) > CardText.MaxLength;
}
