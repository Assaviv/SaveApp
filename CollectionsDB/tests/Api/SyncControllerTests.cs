using CollectionsDB.Application.Sync;
using CollectionsDB.Controllers;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;

namespace CollectionsService.Tests.Api;

public class SyncControllerTests
{
    private readonly ISyncService _service = Substitute.For<ISyncService>();

    public SyncControllerTests() =>
        _service.GetChangesAsync(Arg.Any<long>(), Arg.Any<int>()).Returns(new Changes(1, false, false, [], [], []));

    [Fact]
    public async Task NegativeSince_Is400()
    {
        var result = await new SyncController(_service).GetChanges(-1);

        Assert.IsType<BadRequestObjectResult>(result.Result);
        await _service.DidNotReceive().GetChangesAsync(Arg.Any<long>(), Arg.Any<int>());
    }

    [Theory]
    [InlineData(500, 500)]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(5000, 1000)]
    public async Task Limit_IsClampedTo1Through1000(int limit, int expected)
    {
        await new SyncController(_service).GetChanges(3, limit);

        await _service.Received(1).GetChangesAsync(3, expected);
    }

    [Fact]
    public async Task ReturnsTheMappedChanges()
    {
        _service.GetChangesAsync(0, 500).Returns(new Changes(9, false, true, [], [], []));

        var result = await new SyncController(_service).GetChanges(0);

        Assert.Equal(9, result.Value!.Version);
        Assert.True(result.Value.Reset);
    }
}
