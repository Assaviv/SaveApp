using Card = SaveApp.Contracts.CardResponse;

namespace SaveApp.Search.Rag;

public sealed class RagService(
    CardSearch search,
    OllamaCardAnswerService answerService) : IRagService
{
    public Task<List<Card>> SearchCardsAsync(string query) => search.SearchCardsAsync(query);

    public IAsyncEnumerable<string> StreamAnswerAsync(
        string question,
        IReadOnlyList<Card> results,
        CancellationToken cancellationToken = default) =>
        answerService.StreamAnswerAsync(question, results, cancellationToken);
}
