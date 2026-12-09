using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace CollectionsDB.Persistence;

/// <summary>
/// Runs the embedded Persistence/Sql/*.sql files (triggers, views: what EF can't model), in name order.
/// Kept out of migrations so regenerating InitialCreate can't drop them. They run after Migrate() on
/// every startup, so each file must be idempotent (CREATE OR REPLACE, IF NOT EXISTS).
/// </summary>
public static class SqlScripts
{
    public static void ApplySqlScripts(this DatabaseFacade database)
    {
        var assembly = typeof(SqlScripts).Assembly;
        database.OpenConnection();
        try
        {
            foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("Sql/")).Order())
            {
                using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
                // Straight to the connection, not ExecuteSqlRaw: EF runs that SQL through string.Format,
                // so a literal such as '{}'::jsonb would throw FormatException.
                using var command = database.GetDbConnection().CreateCommand();
                command.CommandText = reader.ReadToEnd();
                command.ExecuteNonQuery();
            }
        }
        finally
        {
            database.CloseConnection();
        }
    }
}
