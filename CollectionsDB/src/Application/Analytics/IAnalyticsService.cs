using SaveApp.Contracts;

namespace CollectionsDB.Application.Analytics;

public interface IAnalyticsService
{
    /// <summary>
    /// Automatic insights for all of the user's collections (<paramref name="collectionId"/> null) or for one.
    /// Null when that collection doesn't exist or isn't the user's.
    /// </summary>
    Task<AnalyticsOverviewResponse?> GetOverviewAsync(string? collectionId);
}
