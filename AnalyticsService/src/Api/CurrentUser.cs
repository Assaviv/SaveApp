using System.Text.Json;
using SaveApp.Contracts;

namespace SaveApp.Analytics.Api;

public interface ICurrentUser
{
    /// <summary>The user's id (the JWT's sub), or null when the request carries no valid X-Profile.</summary>
    string? Id { get; }
}

/// <summary>
/// The request's user, from the X-Profile header the gateway sets (<see cref="UserProfile"/>,
/// contracts/schemas/user-profile.yaml). The gateway strips any X-Profile a client sends, so only it can set one.
/// </summary>
public sealed class CurrentUser(IHttpContextAccessor accessor, ILogger<CurrentUser> logger) : ICurrentUser
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly Lazy<string?> _id = new(() => Read(accessor.HttpContext, logger));

    public string? Id => _id.Value;

    private static string? Read(HttpContext? context, ILogger logger)
    {
        var header = context?.Request.Headers["X-Profile"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(header)) return null;

        try
        {
            var id = JsonSerializer.Deserialize<UserProfile>(header, JsonOptions)?.Id;
            return string.IsNullOrWhiteSpace(id) ? null : id;
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Received an invalid X-Profile header");
            return null;
        }
    }
}
