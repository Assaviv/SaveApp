using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace SaveApp.Media;

/// <summary>Bound from the <c>Media</c> config section.</summary>
public sealed class MediaOptions
{
    public const string Section = "Media";

    /// <summary>The gateway refuses bodies over 21 MB (RequestSize on its media-files route): raise both together.</summary>
    [Range(1, long.MaxValue)]
    public long MaxFileBytes { get; set; } = 20 * 1024 * 1024;

    [ValidateObjectMembers]
    public StoreOptions Store { get; set; } = new();
}

/// <summary>Any S3-compatible store.</summary>
public sealed class StoreOptions
{
    /// <summary>Links are signed for this address, so the gateway's MEDIA_STORE_URL must be exactly the same.</summary>
    [Required, Url]
    public string Endpoint { get; set; } = "";

    [Required]
    public string AccessKey { get; set; } = "";

    [Required]
    public string SecretKey { get; set; } = "";
}

[OptionsValidator]
public sealed partial class MediaOptionsValidator : IValidateOptions<MediaOptions>;
