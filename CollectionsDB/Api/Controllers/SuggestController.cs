using CollectionsDB.Api.Contracts.Cards;
using CollectionsDB.Api.Contracts.Suggest;
using CollectionsDB.Services.Llm;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CollectionsDB.Controllers;

/// <summary>AI completion of a card's value while it is typed. Reads no stored data.</summary>
[ApiController]
[Route("api/Suggest")]
public sealed class SuggestController(
    OllamaCardSuggestService suggestService,
    IOptions<SuggestOptions> options,
    ILogger<SuggestController> logger) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<SuggestResponse>> Suggest([FromBody] SuggestRequest request)
    {
        var limits = options.Value;
        if (request.CardType is not (CardTypeContract.KEY_VALUE or CardTypeContract.STORY))
            return BadRequest("Suggestions support KEY_VALUE and STORY cards only.");

        var value = request.Value ?? "";
        var key = request.Key ?? "";
        if (string.IsNullOrWhiteSpace(value) && string.IsNullOrWhiteSpace(key))
            return BadRequest("Type something in the key or the value first.");
        if (value.Length > limits.MaxValueChars || value.AsSpan().IndexOfAny('\r', '\n') >= 0)
            return BadRequest($"Autocomplete needs one paragraph of at most {limits.MaxValueChars} characters.");

        // The context is only a hint for the model: cut it to size rather than reject the request.
        var examples = (request.Collection?.Examples ?? [])
            .Take(limits.MaxExamples)
            .Select(e => (
                TextLimits.Truncate(e.Key, limits.MaxExampleChars),
                TextLimits.Truncate(e.Value, limits.MaxExampleChars)))
            .ToList();

        try
        {
            var text = await suggestService.SuggestAsync(
                value,
                TextLimits.Truncate(key, limits.MaxKeyChars),
                TextLimits.Truncate(request.Collection?.Title, limits.MaxTitleChars),
                TextLimits.Truncate(request.Collection?.Description, limits.MaxDescriptionChars),
                examples,
                HttpContext.RequestAborted);
            return new SuggestResponse(text);
        }
        catch (Exception) when (HttpContext.RequestAborted.IsCancellationRequested)
        {
            // The client typed on and dropped this request: nobody reads the response.
            // Not only OperationCanceledException: OllamaSharp's StreamToEndAsync throws InvalidOperationException on a cut stream.
            return new EmptyResult();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // Ollama down or too slow (HttpClient timeout). A missing suggestion is harmless.
            logger.LogWarning(ex, "Card suggestion failed");
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }
}
