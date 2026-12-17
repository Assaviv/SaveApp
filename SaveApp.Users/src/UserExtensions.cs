using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace SaveApp.Users;

public static class UserExtensions
{
    /// <summary>The request's user (<see cref="CurrentUser"/>, from X-Profile) as a scoped <see cref="ICurrentUser"/> and <see cref="IUserContext"/>.</summary>
    public static IServiceCollection AddCurrentUser(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<CurrentUser>();
        services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<CurrentUser>());
        services.AddScoped<IUserContext>(sp => sp.GetRequiredService<CurrentUser>());
        return services;
    }

    /// <summary>
    /// Answers 401 when a request reaches code that needs a user and has none (<see cref="CurrentUser.UserId"/> throws
    /// <see cref="UnauthorizedAccessException"/>), instead of a 500. Other exceptions pass through untouched. A response
    /// that has already started (e.g. an SSE stream) can't change its status, so the exception is rethrown then.
    /// </summary>
    public static IApplicationBuilder UseUnauthorizedAs401(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (UnauthorizedAccessException) when (!context.Response.HasStarted)
            {
                context.Response.Clear();
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            }
        });
}
