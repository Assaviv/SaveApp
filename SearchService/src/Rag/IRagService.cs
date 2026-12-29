using Card = SaveApp.Contracts.CardResponse;

namespace SaveApp.Search.Rag;

public interface IRagService
{
    Task<List<Card>> SearchCardsAsync(string query);
    IAsyncEnumerable<string> StreamAnswerAsync(
        string question,
        IReadOnlyList<Card> results,
        CancellationToken cancellationToken = default);
}
