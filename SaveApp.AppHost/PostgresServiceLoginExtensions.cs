public static class PostgresServiceLoginExtensions
{
    /// <summary>
    /// Gives a backend service its own least-privilege Postgres login (never the superuser) and returns its
    /// connection string. All names follow from the service's: "search-service" is the role search_service, with
    /// the generated, persisted parameter search-service-password, passed to Postgres as SEARCH_SERVICE_PASSWORD.
    /// The role and its schema are created by the service's script in Postgres/init (fresh volume only).
    /// </summary>
    public static ReferenceExpression AddServiceLogin(
        this IResourceBuilder<PostgresDatabaseResource> database,
        IResourceBuilder<PostgresServerResource> postgres,
        string service)
    {
        var role = service.Replace('-', '_');

        // No special characters, so the password needs no escaping in the connection string.
        var password = postgres.ApplicationBuilder.AddParameter($"{service}-password",
            new GenerateParameterDefault { MinLength = 32, Special = false }, secret: true, persist: true);

        postgres.WithEnvironment($"{role.ToUpperInvariant()}_PASSWORD", password);

        return ReferenceExpression.Create(
            $"Host={postgres.Resource.Host};Port={postgres.Resource.Port};Database={database.Resource.DatabaseName};Username={role};Password={password}");
    }
}
