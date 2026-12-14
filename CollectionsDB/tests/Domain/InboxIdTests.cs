using CollectionsDB.Domain.Collections;

namespace CollectionsService.Tests.Domain;

public class InboxIdTests
{
    // Reference values from Python: uuid.uuid5(UUID('6f1c2b7e-3d4a-4f6b-9a8e-2c5d7e9f1a3b'), name).
    [Theory]
    [InlineData("dev", "61b722bb-e4a7-598a-a221-41a3b615eb97")]
    [InlineData("user-ä", "a7fc5ed6-3bf5-5497-8355-0dcd74ea3ebf")]
    public void For_MatchesRfc4122Uuid5(string userId, string expected)
    {
        Assert.Equal(expected, InboxId.For(userId));
    }

    [Fact]
    public void For_Is36Chars_SoItFitsTheIdRoutes()
    {
        Assert.Equal(36, InboxId.For("some-keycloak-sub").Length);
    }

    [Fact]
    public void For_IsDeterministic_AndDiffersPerUser()
    {
        Assert.Equal(InboxId.For("a"), InboxId.For("a"));
        Assert.NotEqual(InboxId.For("a"), InboxId.For("b"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void For_BlankUser_Throws(string? userId)
    {
        Assert.ThrowsAny<ArgumentException>(() => InboxId.For(userId!));
    }
}
