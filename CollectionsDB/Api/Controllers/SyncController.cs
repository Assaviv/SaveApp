using CollectionsDB.Api.Contracts.Sync;
using CollectionsDB.Api.Mapping;
using CollectionsDB.Application.Sync;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace CollectionsDB.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class SyncController(ISyncService syncService) : ControllerBase
{
    /// <summary>
    /// What changed for the user after version <paramref name="since"/>, in version order. Send the returned
    /// <c>version</c> as the next <c>since</c> and repeat while <c>hasMore</c>. <c>since=0</c> is a reset.
    /// </summary>
    [HttpGet("changes")]
    public async Task<ActionResult<ChangesResponse>> GetChanges([FromQuery, BindRequired] long since, [FromQuery] int limit = 500)
    {
        if (since < 0)
        {
            return BadRequest("since must be 0 or greater.");
        }

        var changes = await syncService.GetChangesAsync(since, Math.Clamp(limit, 1, 1000));
        return changes.ToResponse();
    }
}
