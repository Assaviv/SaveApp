using Microsoft.EntityFrameworkCore;
using Pgvector;
using Pgvector.EntityFrameworkCore;
using SaveApp.Contracts;
using SaveApp.Search.Embeddings;
using SaveApp.Search.Persistence;
using SaveApp.Users;

namespace SaveApp.Search.Rag;

public sealed class RagService(
    SearchDbContext db,
    ICurrentUser user,
    EmbeddingService embeddings,
    OllamaCardAnswerService answerService) : IRagService
{
    private const double MaxDistance = 0.5; // cosine
    private const int MaxResults = 3;

    public async Task<List<CardResponse>> SearchCardsAsync(string query, CancellationToken cancellationToken = default)
    {
        _ = user.UserId; // no user: throws (401) before the embedder is asked

        var queryVector = new Vector((await embeddings.GetQueryEmbeddingAsync(query, cancellationToken)).ToArray());

        // An exact scan of this user's rows (query filter + primary key). Tombstones have no embedding.
        return await db.Cards
            .AsNoTracking()
            .Where(c => c.Embedding != null)
            .Select(c => new { c.Card, Distance = c.Embedding!.CosineDistance(queryVector) })
            .Where(x => x.Distance <= MaxDistance)
            .OrderBy(x => x.Distance)
            .Take(MaxResults)
            .Select(x => x.Card!)
            .ToListAsync(cancellationToken);
    }

    public IAsyncEnumerable<string> StreamAnswerAsync(
        string question,
        IReadOnlyList<CardResponse> results,
        CancellationToken cancellationToken = default) =>
        answerService.StreamAnswerAsync(question, results, cancellationToken);
}
