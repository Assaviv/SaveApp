using SaveApp.Contracts;
using CollectionsDB.Api.Mapping;
using CollectionsDB.Application.Collections;
using Microsoft.AspNetCore.Mvc;

namespace CollectionsDB.Controllers;

[ApiController]
[Route("api/[controller]")]
public class CollectionsController : ControllerBase
{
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
        if (RequestLimits.Error(request) is { } error) return BadRequest(error);

        var newCollection = request.ToDomain();

        await _collectionsService.CreateCollectionAsync(newCollection);

        return CreatedAtAction(nameof(Get), new { id = newCollection.Id }, newCollection.ToResponse());
    }

    [HttpPut("{id:length(36)}")]
    public async Task<IActionResult> Update(string id, UpdateCollectionRequest request)
    {
        if (RequestLimits.Error(request) is { } error) return BadRequest(error);

        return await _collectionsService.UpdateCollectionAsync(id, request.Title, request.Description, request.Emoji)
            ? NoContent()
            : NotFound();
    }

    [HttpDelete("{id:length(36)}")]
    public async Task<IActionResult> Delete(string id)
    {
        // 204 even when nothing was deleted: the client's outbox replays a delete whose answer it never got, and two
        // devices can delete the same collection. The inbox can't be deleted; the client's next sync brings it back.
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

        var newCard = request.ToDomain();
        if (RequestLimits.Error(newCard) is { } error) return BadRequest(error);

        await _collectionsService.CreateCardAsync(id, newCard);

        return CreatedAtAction(nameof(Get), new { id }, newCard.ToResponse());
    }

    [HttpDelete("{id:length(36)}/Cards")]
    public async Task<IActionResult> DeleteCardFromCollection([FromRoute] string id, [FromBody] DeleteCardRequest cardId)
    {
        await _collectionsService.DeleteCardAsync(id, cardId.CardId);
        return Ok();
    }

    // {id} is the target collection. The card keeps its id.
    // Moves a card to collection {id} at the rank the client picked. A move within the same collection
    // is a reorder. Idempotent (same target + rank), so outbox retries are safe.
    [HttpPost("{id:length(36)}/Cards/{cardId}/move")]
    public async Task<IActionResult> MoveCard([FromRoute] string id, [FromRoute] string cardId, [FromBody] MoveCardRequest request) =>
        await _collectionsService.MoveCardAsync(cardId, id, request.Rank) ? Ok() : NotFound();

    // Updates a card's content, wherever the card is now: another device may have moved it out of {id} since.
    // Its collection and rank are kept; those change through …/move.
    [HttpPut("{id:length(36)}/Cards")]
    public async Task<IActionResult> UpdateCardInCollection([FromRoute] string id, [FromBody] CardRequest request)
    {
        var card = request.ToDomain();
        if (RequestLimits.Error(card) is { } error) return BadRequest(error);

        return await _collectionsService.UpdateCardAsync(id, card) ? Ok() : NotFound();
    }
}
