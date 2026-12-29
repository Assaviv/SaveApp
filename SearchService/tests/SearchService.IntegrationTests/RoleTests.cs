using Npgsql;
using SaveApp.Search.IntegrationTests.Support;

namespace SaveApp.Search.IntegrationTests;

[Collection(PostgresCollection.Name)]
public class RoleTests(PostgresFixture postgres)
{
    [Theory]
    [InlineData("SELECT count(*) FROM collections.cards")]
    [InlineData("SELECT count(*) FROM collections.collections")]
    public async Task SearchService_CannotReadCollectionsTables(string sql)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() => postgres.ScalarAsync<long>(sql));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }
}
