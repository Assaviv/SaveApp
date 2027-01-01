using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace SaveApp.Media.IntegrationTests.Support;

/// <summary>MediaService's real Program.cs.</summary>
public sealed class MediaApi(string connectionString, string storeEndpoint, string storeSecret) : WebApplicationFactory<MediaController>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("MediaDB:ConnectionString", connectionString);
        builder.UseSetting("Media:Store:Endpoint", storeEndpoint);
        builder.UseSetting("Media:Store:AccessKey", "test-key");
        builder.UseSetting("Media:Store:SecretKey", storeSecret);
    }

    /// <summary>A client whose requests carry the gateway's X-Profile header for <paramref name="userId"/>.</summary>
    public HttpClient ClientFor(string userId)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add("X-Profile", JsonSerializer.Serialize(new { id = userId, name = userId }));
        return client;
    }
}
