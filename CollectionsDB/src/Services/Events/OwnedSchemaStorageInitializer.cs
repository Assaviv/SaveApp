using System.Text.RegularExpressions;
using DotNetCore.CAP;
using DotNetCore.CAP.Persistence;
using DotNetCore.CAP.PostgreSql;
using Microsoft.Extensions.Options;

namespace CollectionsDB.Services.Events;

/// <summary>
/// CAP's table script without its <c>CREATE SCHEMA</c>: Postgres checks the database's CREATE privilege before
/// <c>IF NOT EXISTS</c>, and <c>collections_service</c> may not create schemas. The init script already made
/// <c>collections</c> (owned by the service), so the tables (<c>published</c>, <c>received</c>) still go there.
/// </summary>
public sealed partial class OwnedSchemaStorageInitializer(
    ILogger<PostgreSqlStorageInitializer> logger,
    IOptions<PostgreSqlOptions> options,
    IOptions<CapOptions> capOptions)
    : PostgreSqlStorageInitializer(logger, options, capOptions)
{
    protected override string CreateDbTablesScript(string schema) =>
        CreateSchema().Replace(base.CreateDbTablesScript(schema), "");

    [GeneratedRegex(@"CREATE\s+SCHEMA[^;]*;", RegexOptions.IgnoreCase)]
    private static partial Regex CreateSchema();
}
