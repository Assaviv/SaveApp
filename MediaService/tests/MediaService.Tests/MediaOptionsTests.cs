namespace SaveApp.Media.Tests;

public class MediaOptionsTests
{
    private static MediaOptions Options(string endpoint = "http://localhost:8333", string key = "key", string secret = "secret") =>
        new() { Store = new StoreOptions { Endpoint = endpoint, AccessKey = key, SecretKey = secret } };

    [Fact]
    public void DefaultLimit_Is20Megabytes() => Assert.Equal(20 * 1024 * 1024, new MediaOptions().MaxFileBytes);

    [Fact]
    public void ACompleteStore_IsValid() => Assert.True(new MediaOptionsValidator().Validate(null, Options()).Succeeded);

    [Fact]
    public void AMissingAddressOrKey_StopsTheStart()
    {
        foreach (var options in new[] { Options(endpoint: "not a url"), Options(key: ""), Options(secret: "") })
        {
            Assert.True(new MediaOptionsValidator().Validate(null, options).Failed);
        }
    }
}
