using CollectionsDB.Domain.Cards;

namespace CollectionsService.Tests.Domain;

public class CardTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Id_BlankFromClient_GetsAFreshGuid(string? id)
    {
        var card = new Card { Id = id! };

        Assert.True(Guid.TryParse(card.Id, out _));
    }

    [Fact]
    public void Id_GivenByClient_IsKept()
    {
        var card = new Card { Id = "client-id" };

        Assert.Equal("client-id", card.Id);
    }
}
