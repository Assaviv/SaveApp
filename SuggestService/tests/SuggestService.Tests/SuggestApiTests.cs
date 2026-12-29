using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using SaveApp.Contracts;
using SaveApp.Suggest.Tests.Support;

namespace SaveApp.Suggest.Tests;

/// <summary>The real Program.cs over HTTP, with a fake Ollama.</summary>
public sealed class SuggestApiTests : IDisposable
{
    private readonly FakeHttpHandler _ollama = Ollama.ChatHandler("pet is a dog");
    private readonly WebApplicationFactory<SuggestController> _api;

    public SuggestApiTests()
    {
        _api = new WebApplicationFactory<SuggestController>().WithWebHostBuilder(host => host
            .UseEnvironment("Testing")
            .ConfigureTestServices(services => services
                .AddHttpClient<OllamaCardSuggestService>().ConfigurePrimaryHttpMessageHandler(() => _ollama)));
    }

    public void Dispose() => _api.Dispose();

    private Task<HttpResponseMessage> Post(string cardType, bool withUser = true)
    {
        var client = _api.CreateClient();
        if (withUser) client.DefaultRequestHeaders.Add("X-Profile", """{"id":"user-1","name":"dev"}""");
        var body = $$"""{"cardType":"{{cardType}}","key":"Pet","value":"My favorite p"}""";
        return client.PostAsync("/api/Suggest", new StringContent(body, Encoding.UTF8, "application/json"));
    }

    [Theory]
    [InlineData("KEY_VALUE")]
    [InlineData("IMAGE")] // would be a 400: the user is checked first
    public async Task NoUser_Is401_AndOllamaIsNotCalled(string cardType)
    {
        var response = await Post(cardType, withUser: false);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_ollama.Requests);
    }

    [Fact]
    public async Task WithUser_ReturnsTheContinuation_AndReadsTheCardTypeByName()
    {
        var response = await Post("KEY_VALUE");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("et is a dog", (await response.Content.ReadFromJsonAsync<SuggestResponse>())!.Text);
    }

    [Fact]
    public async Task UnsupportedCardType_Is400()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await Post("IMAGE")).StatusCode);
    }
}
