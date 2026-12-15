using CollectionsDB.Application.Analytics;
using Microsoft.AspNetCore.Mvc;
using SaveApp.Contracts;

namespace CollectionsDB.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class AnalyticsController(IAnalyticsService analyticsService) : ControllerBase
{
    /// <summary>Automatic insights for all collections, or for <paramref name="collectionId"/> only. 404 if it isn't the user's.</summary>
    [HttpGet("overview")]
    public async Task<ActionResult<AnalyticsOverviewResponse>> GetOverview([FromQuery] string? collectionId)
    {
        var overview = await analyticsService.GetOverviewAsync(string.IsNullOrWhiteSpace(collectionId) ? null : collectionId);
        return overview is null ? NotFound() : overview;
    }
}
