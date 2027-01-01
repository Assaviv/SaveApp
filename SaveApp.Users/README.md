# SaveApp.Users

The request's user, shared by every .NET backend service (CollectionsService, AnalyticsService, SearchService, SuggestService, MediaService), so they all read the identity the same way and all answer **401** when it is missing.

```mermaid
flowchart LR
    GW["SaveAppGateway<br/>sets X-Profile from the JWT"] -->|"X-Profile: {id, name}"| MW["UseUnauthorizedAs401<br/>(middleware)"]
    MW --> EP[Controller / service]
    EP -->|"ICurrentUser.UserId"| CU["CurrentUser<br/>parses X-Profile (UserProfile)"]
    CU -. "no user: throws UnauthorizedAccessException" .-> MW
    MW -. "401" .-> GW
```

| Type | What |
|---|---|
| `ICurrentUser` | `UserId` (the JWT's `sub`) and `Username`. `UserId` **throws `UnauthorizedAccessException`** when there is no usable user, so no code can run a query for "nobody". |
| `IUserContext` | `ICurrentUser` plus `Set(userId, username)`, for work without an HTTP request (future Kafka consumers, jobs): resolve it in a new DI scope and call `Set`. |
| `CurrentUser` | Implements both. Reads the gateway's `X-Profile` header into the generated `UserProfile` (`contracts/schemas/user-profile.yaml`); a missing, invalid or id-less header is no user. The gateway strips any client-sent `X-Profile`, so only it can set one. |
| `AddCurrentUser()` | Registers `CurrentUser` (scoped) as `ICurrentUser` and `IUserContext`, plus `IHttpContextAccessor`. |
| `UseUnauthorizedAs401()` | Middleware: turns that `UnauthorizedAccessException` into a 401 (empty body) instead of a 500. Other exceptions pass through. A response that already started (an SSE stream) can't change its status, so then the exception is rethrown; read the user before starting one. |

A service uses it like this:

```csharp
builder.Services.AddCurrentUser();
// …
app.UseUnauthorizedAs401();
app.MapControllers();
```

Tests: `dotnet test SaveApp.Users/tests/SaveApp.Users.Tests` (header parsing, `Set`, and the middleware).
