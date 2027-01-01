using Npgsql;
using SaveApp.Media.IntegrationTests.Support;

namespace SaveApp.Media.IntegrationTests;

[Collection(MediaCollection.Name)]
public class RoleTests(MediaFixture fixture)
{
    [Fact]
    public async Task MediaService_CannotReadCollectionsTables()
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM collections.cards", connection);

        var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteScalarAsync());

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }
}
