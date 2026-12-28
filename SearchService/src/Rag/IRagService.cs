using SaveApp.Contracts;

namespace SaveApp.Search.Rag;

public interface IRagService
{
    /// <summary>The current user's nearest cards to <paramref name="query"/>, nearest first.</summary>
    Task<List<CardResponse>> SearchCardsAsync(string query, CancellationToken cancellationToken = default);

    IAsyncEnumerable<string> StreamAnswerAsync(
        string question,
        IReadOnlyList<CardResponse> results,
        CancellationToken cancellationToken = default);
}
