using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SaveApp.Contracts;
using SaveApp.Media.Files;

namespace SaveApp.Media;

[ApiController]
[Route("api/Media")]
public sealed class MediaController(MediaFiles files, IOptions<MediaOptions> options, ILogger<MediaController> logger)
    : ControllerBase
{
    private const int MaxFiles = 50;

    [HttpPost("uploads")]
    public async Task<ActionResult<CreateUploadsResponse>> CreateUploads(CreateUploadsRequest request)
    {
        if (Refuse(request.Files) is { } reason) return Problem(reason, statusCode: StatusCodes.Status400BadRequest);

        foreach (var file in request.Files) file.ContentType = ContentTypes.Normalize(file.ContentType)!;
        try
        {
            return new CreateUploadsResponse { Files = await files.CreateUploadsAsync(request.Files.ToList()) };
        }
        catch (StoreUnavailableException e)
        {
            return StoreUnavailable(e);
        }
    }

    [HttpPost("confirm")]
    public async Task<ActionResult<ConfirmUploadsResponse>> Confirm(MediaFilesRequest request)
    {
        if (request.Ids is null || request.Ids.Count > MaxFiles) return TooManyIds();

        var ids = request.Ids.Distinct().ToList();
        try
        {
            var ready = await files.ConfirmAsync(ids);
            return new ConfirmUploadsResponse { Files = ids.Select(id => new ConfirmedFile { Id = id, Ready = ready.Contains(id) }).ToList() };
        }
        catch (StoreUnavailableException e)
        {
            return StoreUnavailable(e);
        }
    }

    [HttpPost("links")]
    public async Task<ActionResult<ReadLinksResponse>> CreateReadLinks(MediaFilesRequest request)
    {
        if (request.Ids is null || request.Ids.Count > MaxFiles) return TooManyIds();

        return new ReadLinksResponse { Files = await files.CreateReadLinksAsync(request.Ids.ToList()) };
    }

    /// <summary>Why the files can't be uploaded, or null.</summary>
    private string? Refuse(ICollection<UploadFile>? requested)
    {
        if (requested is null || requested.Count > MaxFiles || requested.Contains(null!)) return $"Send at most {MaxFiles} files.";
        if (requested.DistinctBy(f => f.Id).Count() != requested.Count) return "The same id is there twice.";

        var maxBytes = options.Value.MaxFileBytes;
        foreach (var file in requested)
        {
            if (file.Size < 1 || file.Size > maxBytes) return $"File {file.Id}: the size must be 1 to {maxBytes} bytes.";
            if (ContentTypes.Normalize(file.ContentType) is null) return $"File {file.Id}: only images (not SVG) and audio can be uploaded.";
        }

        return null;
    }

    private ObjectResult TooManyIds() => Problem($"Send at most {MaxFiles} ids.", statusCode: StatusCodes.Status400BadRequest);

    private StatusCodeResult StoreUnavailable(StoreUnavailableException e)
    {
        logger.LogError(e, "The media store didn't answer");
        return StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
}
