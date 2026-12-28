using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using SaveApp.Contracts;

namespace SaveApp.Search.Rag;

[ApiController]
[Route("api/RAG")]
public sealed class RAGController(IRagService ragService) : ControllerBase
{
    private static readonly JsonSerializerOptions SseJsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Searches saved memories, then streams the generated answer as server-sent events.
    /// The first event contains the retrieved cards, followed by one event per generated text chunk.
    /// </summary>
    [HttpPost("search")]
    [Produces("text/event-stream")]
    public async Task Search([FromBody] string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            await Response.WriteAsync("The search query is null or empty.");
            return;
        }

        // Reads the user, so a request without one is a 401 before the stream starts.
        var cards = await ragService.SearchCardsAsync(query, HttpContext.RequestAborted);

        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache, no-transform";
        Response.Headers.Append("X-Accel-Buffering", "no");

        await Response.StartAsync(HttpContext.RequestAborted);
        await WriteSseEventAsync("cards", JsonSerializer.Serialize(cards, SseJsonOptions), HttpContext.RequestAborted);

        try
        {
            await GenerateTokens(query, cards);
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
        {
            // Stop generation when the client closes the stream.
        }
        catch (Exception)
        {
            await WriteSseEventAsync(
                "error", JsonSerializer.Serialize("Answer generation failed."), CancellationToken.None);
        }
    }

    private async Task GenerateTokens(string query, List<CardResponse> cards)
    {
        await foreach (var token in ragService.StreamAnswerAsync(
                           query, cards, HttpContext.RequestAborted))
        {
            await WriteSseEventAsync("token", JsonSerializer.Serialize(token), HttpContext.RequestAborted);
        }

        await WriteSseEventAsync("done", "{}", HttpContext.RequestAborted);
    }

    private async Task WriteSseEventAsync(string eventName, string data, CancellationToken cancellationToken)
    {
        await Response.WriteAsync($"event: {eventName}\ndata: {data}\n\n", cancellationToken);
        await Response.Body.FlushAsync(cancellationToken);
    }
}
