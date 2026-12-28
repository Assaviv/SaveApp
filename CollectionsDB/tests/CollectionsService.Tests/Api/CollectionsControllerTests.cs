using CollectionsDB.Application.Collections;
using CollectionsDB.Controllers;
using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using SaveApp.Contracts;

namespace CollectionsService.Tests.Api;

public class CollectionsControllerTests
{
    private const string Id = "00000000-0000-0000-0000-000000000001";

    private readonly ICollectionsService _service = Substitute.For<ICollectionsService>();
    private CollectionsController Controller => new(_service);

    [Fact]
    public async Task Get_Missing_Is404()
    {
        var result = await Controller.Get(Id);

        Assert.IsType<NotFoundResult>(result.Result);
    }

    [Fact]
    public async Task Get_ReturnsTheCollectionWithItsCards()
    {
        _service.GetCollectionAsync(Id).Returns(new Collection
        {
            Id = Id, Title = "T", Description = "D",
            Cards = [new Card { Id = "k1", CollectionId = Id, Key = "a" }]
        });

        var result = await Controller.Get(Id);

        Assert.Equal(Id, result.Value!.Id);
        Assert.Equal("k1", Assert.Single(result.Value.Cards).Id);
    }

    [Fact]
    public async Task Post_CreatesAndReturns201()
    {
        var request = new CreateCollectionRequest { Id = Id, Title = "T", Description = "D", Emoji = "📚" };

        var result = await Controller.Post(request);

        var created = Assert.IsType<CreatedAtActionResult>(result);
        Assert.Equal(nameof(CollectionsController.Get), created.ActionName);
        Assert.Equal(Id, created.RouteValues!["id"]);
        Assert.Equal(Id, Assert.IsType<CollectionResponse>(created.Value).Id);
        await _service.Received(1).CreateCollectionAsync(Arg.Is<Collection>(c => c.Id == Id && c.Title == "T"));
    }

    [Theory]
    [InlineData(true, typeof(NoContentResult))]
    [InlineData(false, typeof(NotFoundResult))]
    public async Task Update_MapsTheServiceResult(bool updated, Type expected)
    {
        _service.UpdateCollectionAsync(Id, "T", "D", "E").Returns(updated);

        var result = await Controller.Update(Id, new UpdateCollectionRequest { Title = "T", Description = "D", Emoji = "E" });

        Assert.IsType(expected, result);
    }

    [Fact]
    public async Task Delete_Missing_Is404()
    {
        Assert.IsType<NotFoundResult>(await Controller.Delete(Id));
        await _service.DidNotReceive().RemoveCollectionAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task Delete_Inbox_Is204_SoTheOutboxStopsRetrying()
    {
        _service.GetCollectionAsync(Id).Returns(new Collection { Id = Id, Kind = CollectionKind.INBOX });
        _service.RemoveCollectionAsync(Id).Returns(false);

        Assert.IsType<NoContentResult>(await Controller.Delete(Id));
    }

    [Fact]
    public async Task Delete_Existing_RemovesIt()
    {
        _service.GetCollectionAsync(Id).Returns(new Collection { Id = Id });
        _service.RemoveCollectionAsync(Id).Returns(true);

        Assert.IsType<NoContentResult>(await Controller.Delete(Id));
        await _service.Received(1).RemoveCollectionAsync(Id);
    }

    [Fact]
    public async Task InsertCard_Null_Is400()
    {
        Assert.IsType<BadRequestObjectResult>(await Controller.InsertCardIntoCollection(Id, null!));
    }

    [Fact]
    public async Task InsertCard_CreatesItInTheRouteCollection_KeepingTheClientRank()
    {
        var request = new CardRequest { Id = "card-1", Key = "Dog", CardType = CardType.KEY_VALUE, Rank = "a5" };

        var result = await Controller.InsertCardIntoCollection(Id, request);

        var created = Assert.IsType<CreatedAtActionResult>(result);
        var card = Assert.IsType<CardResponse>(created.Value);
        Assert.Equal(("card-1", "a5"), (card.Id, card.Rank));
        await _service.Received(1).CreateCardAsync(Id, Arg.Is<Card>(c => c.Id == "card-1" && c.Rank == "a5"));
    }

    [Fact]
    public async Task DeleteCard_TakesTheIdFromTheBody()
    {
        Assert.IsType<OkResult>(await Controller.DeleteCardFromCollection(Id, new DeleteCardRequest { CardId = "card-1" }));
        await _service.Received(1).DeleteCardAsync(Id, "card-1");
    }

    [Theory]
    [InlineData(true, typeof(OkResult))]
    [InlineData(false, typeof(NotFoundResult))]
    public async Task MoveCard_RouteIdIsTheTarget(bool moved, Type expected)
    {
        _service.MoveCardAsync("card-1", Id, "b0").Returns(moved);

        var result = await Controller.MoveCard(Id, "card-1", new MoveCardRequest { Rank = "b0" });

        Assert.IsType(expected, result);
    }

    [Theory]
    [InlineData(true, typeof(OkResult))]
    [InlineData(false, typeof(NotFoundResult))]
    public async Task UpdateCard_MapsTheServiceResult(bool updated, Type expected)
    {
        _service.UpdateCardAsync(Id, Arg.Any<Card>()).Returns(updated);

        var result = await Controller.UpdateCardInCollection(Id, new CardRequest { Id = "card-1", Key = "k", CardType = CardType.STORY });

        Assert.IsType(expected, result);
    }

    // key length + value; the media itself doesn't count
    public static TheoryData<CardType, int, object, bool> CardTexts => new()
    {
        { CardType.STORY, 50_000, new string('ש', 100_000), true },
        { CardType.STORY, 50_000, new string('ש', 100_001), false },
        { CardType.IMAGE, 5, "data:image/png;base64," + new string('A', 200_000), true },
        { CardType.AUDIO, 5, new { src = "data:audio/mpeg;base64," + new string('A', 200_000), artist = new string('ש', 149_000) }, true },
        { CardType.AUDIO, 5, new { src = "data:audio/mpeg;base64,AA", artist = new string('ש', 150_000) }, false },
    };

    [Theory]
    [MemberData(nameof(CardTexts), DisableDiscoveryEnumeration = true)]
    public async Task ACardWithTooMuchText_Is400_AndNotSaved(CardType type, int keyLength, object value, bool accepted)
    {
        var request = new CardRequest { Id = "k1", CardType = type, Key = new string('k', keyLength), Value = System.Text.Json.JsonSerializer.SerializeToElement(value), Rank = "a0" };
        _service.UpdateCardAsync(Id, Arg.Any<Card>()).Returns(true);

        var post = await Controller.InsertCardIntoCollection(Id, request);
        var put = await Controller.UpdateCardInCollection(Id, request);

        Assert.Equal(accepted, post is CreatedAtActionResult);
        Assert.Equal(!accepted, post is BadRequestObjectResult);
        Assert.Equal(accepted, put is OkResult);
        Assert.Equal(!accepted, put is BadRequestObjectResult);
        await _service.Received(accepted ? 1 : 0).CreateCardAsync(Id, Arg.Any<Card>());
        await _service.Received(accepted ? 1 : 0).UpdateCardAsync(Id, Arg.Any<Card>());
    }

    [Fact]
    public async Task ACollectionWithTooMuchText_Is400()
    {
        var half = new string('x', 75_001);

        Assert.IsType<BadRequestObjectResult>(await Controller.Post(new CreateCollectionRequest { Id = Id, Title = half, Description = half, Emoji = "" }));
        Assert.IsType<BadRequestObjectResult>(await Controller.Update(Id, new UpdateCollectionRequest { Title = half, Description = half, Emoji = "" }));
    }
}
