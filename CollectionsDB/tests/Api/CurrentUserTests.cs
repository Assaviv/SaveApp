using CollectionsDB.Api.Users;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace CollectionsService.Tests.Api;

public class CurrentUserTests
{
    private static CurrentUser WithHeader(string? header)
    {
        var context = new DefaultHttpContext();
        if (header is not null) context.Request.Headers["X-Profile"] = header;
        return new CurrentUser(new HttpContextAccessor { HttpContext = context }, NullLogger<CurrentUser>.Instance);
    }

    [Fact]
    public void ReadsIdAndNameFromXProfile()
    {
        var user = WithHeader("""{"id":"sub-1","name":"Aviv"}""");

        Assert.Equal("sub-1", user.UserId);
        Assert.Equal("Aviv", user.Username);
    }

    [Fact]
    public void HeaderPropertyNames_AreCaseInsensitive()
    {
        Assert.Equal("sub-1", WithHeader("""{"ID":"sub-1"}""").UserId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"name":"no id"}""")]
    [InlineData("""{"id":"  "}""")]
    public void NoUsableProfile_UserIdThrows(string? header)
    {
        var user = WithHeader(header);

        Assert.Throws<UnauthorizedAccessException>(() => user.UserId);
    }

    [Fact]
    public void NoHttpContext_UserIdThrows_UsernameIsEmpty()
    {
        var user = new CurrentUser(new HttpContextAccessor(), NullLogger<CurrentUser>.Instance);

        Assert.Throws<UnauthorizedAccessException>(() => user.UserId);
        Assert.Equal("", user.Username);
    }

    [Fact]
    public void Set_ActsAsTheGivenUser_ForBackgroundWork()
    {
        var user = new CurrentUser(new HttpContextAccessor(), NullLogger<CurrentUser>.Instance);

        user.Set("worker-user", "Worker");

        Assert.Equal("worker-user", user.UserId);
        Assert.Equal("Worker", user.Username);
    }

    [Fact]
    public void Set_BlankUser_Throws()
    {
        var user = WithHeader(null);

        Assert.ThrowsAny<ArgumentException>(() => user.Set(" "));
    }
}
