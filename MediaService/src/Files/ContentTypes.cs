using Microsoft.Net.Http.Headers;

namespace SaveApp.Media.Files;

internal static class ContentTypes
{
    /// <summary>
    /// The type in lower case without parameters, or null when it isn't allowed: only image/* and audio/*, and no XML
    /// (image/svg+xml and the like), because a browser runs the scripts inside it.
    /// </summary>
    public static string? Normalize(string? contentType) =>
        MediaTypeHeaderValue.TryParse(contentType, out var type)
        && (type.Type.Equals("image", StringComparison.OrdinalIgnoreCase) || type.Type.Equals("audio", StringComparison.OrdinalIgnoreCase))
        && !type.MatchesAllSubTypes
        && !type.SubType.EndsWith("xml", StringComparison.OrdinalIgnoreCase)
            ? type.MediaType.Value!.ToLowerInvariant()
            : null;
}
