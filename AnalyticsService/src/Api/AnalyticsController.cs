using Microsoft.AspNetCore.Mvc;
using SaveApp.Analytics.Application;
using SaveApp.Contracts;

namespace SaveApp.Analytics.Api;

[ApiController]
[Route("api/[controller]")]
public sealed class AnalyticsController(IAnalyticsService analyticsService) : ControllerBase
{
    /// <summary>
    /// Automatic insights for all collections, or for <paramref name="collectionId"/> only. 404 if it isn't the user's;
    /// 401 without a user (UseUnauthorizedAs401).
    /// </summary>
    [HttpGet("overview")]
    public async Task<ActionResult<AnalyticsOverviewResponse>> GetOverview([FromQuery] string? collectionId)
    {
        var overview = await analyticsService.GetOverviewAsync(string.IsNullOrWhiteSpace(collectionId) ? null : collectionId);
        return overview is null ? NotFound() : overview;
    }
}
