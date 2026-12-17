using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace SaveApp.Users.Tests;

public class UnauthorizedAs401Tests
{
    private static async Task<HttpContext> RunAsync(RequestDelegate endpoint)
    {
        var app = new ApplicationBuilder(new ServiceCollection().BuildServiceProvider());
        app.UseUnauthorizedAs401();
        app.Run(endpoint);
        var context = new DefaultHttpContext();
        await app.Build()(context);
        return context;
    }

    [Fact]
    public async Task NoUser_Is401()
    {
        var context = await RunAsync(_ => throw new UnauthorizedAccessException("No user id on the request."));

        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
    }

    [Fact]
    public async Task OtherExceptions_PassThrough()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(_ => throw new InvalidOperationException()));
    }

    [Fact]
    public async Task ASuccessfulRequest_IsUntouched()
    {
        var context = await RunAsync(c => { c.Response.StatusCode = 204; return Task.CompletedTask; });

        Assert.Equal(204, context.Response.StatusCode);
    }
}
