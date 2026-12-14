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
}
