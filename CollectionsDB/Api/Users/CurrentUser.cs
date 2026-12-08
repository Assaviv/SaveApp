using System.Text.Json;

using CollectionsDB.Api.Contracts;
using CollectionsDB.Application.Users;

namespace CollectionsDB.Api.Users;

/// <summary>
/// Scoped user of the current unit of work. On HTTP requests it comes from the
/// X-Profile header the gateway sets (<see cref="UserProfile"/>, contracts/schemas/user-profile.yaml). Background work calls <see cref="Set"/>
/// with the user id taken from the message it is processing.
/// </summary>
public class CurrentUser : IUserContext
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private UserProfile? _profile;

    public CurrentUser(IHttpContextAccessor accessor, ILogger<CurrentUser> logger)
    {
        _profile = ReadProfile(accessor.HttpContext, logger);
    }

    public string UserId =>
        !string.IsNullOrWhiteSpace(_profile?.Id)
            ? _profile.Id
            : throw new UnauthorizedAccessException("No user id on the request.");

    public string Username => _profile?.Name ?? string.Empty;

    public void Set(string userId, string? username = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        _profile = new UserProfile { Id = userId, Name = username };
    }

    private static UserProfile? ReadProfile(HttpContext? context, ILogger logger)
    {
        var header = context?.Request.Headers["X-Profile"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(header)) return null;

        try
        {
            return JsonSerializer.Deserialize<UserProfile>(header, JsonOptions);
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Received an invalid X-Profile header");
            return null;
        }
    }
}
