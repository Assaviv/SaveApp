using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SaveApp.Contracts;
using SaveApp.Media.Files;
using SaveApp.Media.IntegrationTests.Support;

namespace SaveApp.Media.IntegrationTests;

/// <summary>api/Media through the real Program.cs, with the links used on the real store.</summary>
[Collection(MediaCollection.Name)]
public class MediaApiTests(MediaFixture fixture)
{
    private readonly string _userId = NewUser();
    private readonly Guid _id = Guid.NewGuid();
    private readonly byte[] _bytes = RandomBytes(300_000);

    private HttpClient Client => fixture.Api.ClientFor(_userId);

    private static string NewUser() => $"user-{Guid.NewGuid()}";

    private static byte[] RandomBytes(int length)
    {
        var bytes = new byte[length];
        Random.Shared.NextBytes(bytes);
        return bytes;
    }

    private static UploadFile File(Guid id, long size, string contentType = "image/png") => new() { Id = id, ContentType = contentType, Size = size };

    private static Task<HttpResponseMessage> PostUploadsAsync(HttpClient client, params UploadFile[] files) =>
        client.PostAsJsonAsync("api/Media/uploads", new CreateUploadsRequest { Files = files });

    private static async Task<UploadTarget> UploadLinkAsync(HttpClient client, UploadFile file)
    {
        var response = await PostUploadsAsync(client, file);
        response.EnsureSuccessStatusCode();
        return Assert.Single((await response.Content.ReadFromJsonAsync<CreateUploadsResponse>())!.Files);
    }

    private static async Task<Dictionary<Guid, bool>> ConfirmAsync(HttpClient client, params Guid[] ids)
    {
        var response = await client.PostAsJsonAsync("api/Media/confirm", new MediaFilesRequest { Ids = ids });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ConfirmUploadsResponse>())!.Files.ToDictionary(f => f.Id, f => f.Ready);
    }

    private static async Task<List<ReadLink>> ReadLinksAsync(HttpClient client, params Guid[] ids)
    {
        var response = await client.PostAsJsonAsync("api/Media/links", new MediaFilesRequest { Ids = ids });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ReadLinksResponse>())!.Files.ToList();
    }

    /// <summary>The path the store gets from the gateway for a link.</summary>
    private static string StorePath(string url)
    {
        Assert.StartsWith("/files/media/", url);
        return url["/files".Length..];
    }

    private async Task PutAsync(string url, byte[] bytes, string contentType = "image/png")
    {
        var content = new ByteArrayContent(bytes) { Headers = { ContentType = new MediaTypeHeaderValue(contentType) } };
        Assert.Equal(HttpStatusCode.OK, (await fixture.Store.PutAsync(StorePath(url), content)).StatusCode);
    }

    /// <summary>Uploads and confirms <see cref="_bytes"/>.</summary>
    private async Task UploadAsync(string userId, byte[] bytes)
    {
        var client = fixture.Api.ClientFor(userId);
        await PutAsync((await UploadLinkAsync(client, File(_id, bytes.Length))).Url!, bytes);
        Assert.True((await ConfirmAsync(client, _id))[_id]);
    }

    private async Task<MediaFile> RowAsync()
    {
        await using var db = fixture.CreateContext(_userId);
        return await db.Files.AsNoTracking().SingleAsync(f => f.Id == _id);
    }

    private async Task SetRowAsync(FileStatus status, DateTimeOffset? unusedSince)
    {
        await using var db = fixture.CreateContext(_userId);
        await db.Files.Where(f => f.Id == _id)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.Status, status).SetProperty(f => f.UnusedSince, unusedSince));
    }

    [Fact]
    public async Task UploadConfirmAndRead_GiveTheSameBytes_AndRangeIs206()
    {
        var upload = await UploadLinkAsync(Client, File(_id, _bytes.Length));
        Assert.False(upload.Ready);
        Assert.InRange(upload.ExpiresAt!.Value, DateTimeOffset.UtcNow.AddMinutes(14), DateTimeOffset.UtcNow.AddMinutes(16));
        Assert.Empty(await ReadLinksAsync(Client, _id)); // not confirmed yet

        await PutAsync(upload.Url!, _bytes);
        Assert.True((await ConfirmAsync(Client, _id))[_id]);

        var link = Assert.Single(await ReadLinksAsync(Client, _id));
        Assert.InRange(link.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(59), DateTimeOffset.UtcNow.AddMinutes(61));
        Assert.Equal(_bytes, await fixture.Store.GetByteArrayAsync(StorePath(link.Url)));

        var range = new HttpRequestMessage(HttpMethod.Get, StorePath(link.Url)) { Headers = { Range = new RangeHeaderValue(1000, 1999) } };
        var part = await fixture.Store.SendAsync(range);
        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal(_bytes[1000..2000], await part.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task AFile_IsServedWithItsDeclaredType_WhateverTheUploadSaid()
    {
        var upload = await UploadLinkAsync(Client, File(_id, _bytes.Length, "Image/PNG"));
        await PutAsync(upload.Url!, _bytes, "text/html");
        await ConfirmAsync(Client, _id);

        var response = await fixture.Store.GetAsync(StorePath(Assert.Single(await ReadLinksAsync(Client, _id)).Url));

        Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task AMissingOrUnknownFile_IsNotConfirmed()
    {
        var unknown = Guid.NewGuid();
        await UploadLinkAsync(Client, File(_id, _bytes.Length));

        var ready = await ConfirmAsync(Client, _id, unknown, _id);

        Assert.Equal(new Dictionary<Guid, bool> { [_id] = false, [unknown] = false }, ready);
    }

    [Fact]
    public async Task AFileOfTheWrongSize_IsNotConfirmed_AndIsUploadedAgain()
    {
        await PutAsync((await UploadLinkAsync(Client, File(_id, _bytes.Length))).Url!, _bytes[..100]);

        Assert.False((await ConfirmAsync(Client, _id))[_id]);
        Assert.False((await UploadLinkAsync(Client, File(_id, _bytes.Length))).Ready);
    }

    [Fact]
    public async Task EveryCallCanBeRepeated_AndAFileThatIsThereIsNotUploadedAgain()
    {
        var first = await UploadLinkAsync(Client, File(_id, _bytes.Length));
        var second = await UploadLinkAsync(Client, File(_id, _bytes.Length));
        await PutAsync(first.Url!, _bytes);
        await PutAsync(second.Url!, _bytes);

        // Uploaded, but the app closed before confirm.
        var third = await UploadLinkAsync(Client, File(_id, _bytes.Length));
        Assert.True(third.Ready);
        Assert.Null(third.Url);

        Assert.True((await ConfirmAsync(Client, _id))[_id]);
        Assert.True((await ConfirmAsync(Client, _id))[_id]);
        Assert.True((await UploadLinkAsync(Client, File(_id, _bytes.Length))).Ready);
        Assert.Single(await ReadLinksAsync(Client, _id, _id));
    }

    [Fact]
    public async Task Confirm_ChecksAReadyFileAgain_AndRestartsItsUnusedTime()
    {
        await UploadAsync(_userId, _bytes);
        await SetRowAsync(FileStatus.READY, null);

        Assert.True((await ConfirmAsync(Client, _id))[_id]);
        Assert.InRange((await RowAsync()).UnusedSince!.Value, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1));

        // The object changes behind the row (the upload link is still valid).
        await PutAsync((await UploadLinkAsync(Client, File(_id, 5))).Url!, _bytes);
        await SetRowAsync(FileStatus.READY, null);

        Assert.False((await ConfirmAsync(Client, _id))[_id]);
        Assert.Equal(FileStatus.PENDING, (await RowAsync()).Status);
        Assert.Empty(await ReadLinksAsync(Client, _id));
    }

    [Fact]
    public async Task ADeletingFile_IsNotConfirmedOrLinked_UntilItIsUploadedAgain()
    {
        await UploadAsync(_userId, _bytes);
        await SetRowAsync(FileStatus.DELETING, DateTimeOffset.UtcNow.AddDays(-8));

        Assert.False((await ConfirmAsync(Client, _id))[_id]);
        Assert.Empty(await ReadLinksAsync(Client, _id));
        Assert.Equal(FileStatus.DELETING, (await RowAsync()).Status);

        await UploadLinkAsync(Client, File(_id, _bytes.Length));

        var row = await RowAsync();
        Assert.NotEqual(FileStatus.DELETING, row.Status);
        Assert.True(row.UnusedSince > DateTimeOffset.UtcNow.AddMinutes(-1));
    }

    [Fact]
    public async Task CallsForTheSameFilesAtTheSameTime_AllSucceed()
    {
        var ids = Enumerable.Range(0, 20).Select(_ => Guid.NewGuid()).ToArray();

        var responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(i =>
        {
            var order = ids.OrderBy(_ => Random.Shared.Next()).ToArray();
            return i % 3 == 2
                ? Client.PostAsJsonAsync("api/Media/confirm", new MediaFilesRequest { Ids = order })
                : PostUploadsAsync(Client, order.Select(id => File(id, 10)).ToArray());
        }));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
    }

    [Theory]
    [InlineData("image/png", 20 * 1024 * 1024 + 1)]
    [InlineData("image/png", 0)]
    [InlineData("image/svg+xml", 10)]
    [InlineData("text/html", 10)]
    [InlineData("", 10)]
    public async Task ARefusedFile_Is400_AndNothingIsRecorded(string contentType, long size)
    {
        var response = await PostUploadsAsync(Client, File(Guid.NewGuid(), 10), File(_id, size, contentType));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await using var db = fixture.CreateContext(_userId);
        Assert.False(await db.Files.AnyAsync());
    }

    [Fact]
    public async Task AFileOfExactlyTheLimit_IsAllowed() =>
        Assert.NotNull((await UploadLinkAsync(Client, File(_id, 20 * 1024 * 1024))).Url);

    [Fact]
    public async Task TooManyFiles_TheSameIdTwice_OrABrokenBody_Are400()
    {
        var tooMany = Enumerable.Range(0, 51).Select(_ => Guid.NewGuid()).ToArray();
        HttpResponseMessage[] responses =
        [
            await PostUploadsAsync(Client, tooMany.Select(id => File(id, 10)).ToArray()),
            await PostUploadsAsync(Client, File(_id, 10), File(_id, 20)),
            await Client.PostAsJsonAsync("api/Media/uploads", new { files = new object?[] { null } }),
            await Client.PostAsJsonAsync("api/Media/uploads", new { files = (object?)null }),
            await Client.PostAsJsonAsync("api/Media/confirm", new { ids = tooMany }),
            await Client.PostAsJsonAsync("api/Media/links", new { ids = tooMany }),
            await Client.PostAsJsonAsync("api/Media/links", new { ids = new[] { "not-a-uuid" } }),
        ];

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode));
    }

    [Fact]
    public async Task AnotherUsersFile_HasNoLink_AndIsNotConfirmed()
    {
        await UploadAsync(NewUser(), _bytes);

        Assert.False((await ConfirmAsync(Client, _id))[_id]);
        Assert.Empty(await ReadLinksAsync(Client, _id));
    }

    [Fact]
    public async Task TheSameIdFromTwoUsers_IsTwoFiles()
    {
        var other = NewUser();
        var otherBytes = RandomBytes(500);
        await UploadAsync(_userId, _bytes);
        await UploadAsync(other, otherBytes);

        var mine = Assert.Single(await ReadLinksAsync(Client, _id));
        var theirs = Assert.Single(await ReadLinksAsync(fixture.Api.ClientFor(other), _id));

        Assert.Equal(_bytes, await fixture.Store.GetByteArrayAsync(StorePath(mine.Url)));
        Assert.Equal(otherBytes, await fixture.Store.GetByteArrayAsync(StorePath(theirs.Url)));
    }

    [Theory]
    [InlineData("auth0|a b+c%2Fé")]
    public async Task AUserIdWithOddCharacters_Works(string prefix) => await UploadAsync($"{prefix}-{Guid.NewGuid()}", _bytes);

    [Theory]
    [InlineData("..")]
    [InlineData("other/../user")]
    public async Task AUserIdThatCouldLeaveItsFolder_Is401(string userId) =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostUploadsAsync(fixture.Api.ClientFor(userId), File(_id, 10))).StatusCode);

    [Theory]
    [InlineData("uploads")]
    [InlineData("confirm")]
    [InlineData("links")]
    public async Task WithoutAUser_Is401(string action)
    {
        object body = action == "uploads" ? new CreateUploadsRequest { Files = [File(_id, 10)] } : new MediaFilesRequest { Ids = [_id] };

        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.Api.CreateClient().PostAsJsonAsync($"api/Media/{action}", body)).StatusCode);
    }

    [Fact]
    public async Task AnAbsentLink_IsLeftOutOfTheJson()
    {
        await UploadAsync(_userId, _bytes);

        using var json = JsonDocument.Parse(await (await PostUploadsAsync(Client, File(_id, _bytes.Length))).Content.ReadAsStringAsync());

        // The contract says url is a string or not there, never null.
        Assert.False(json.RootElement.GetProperty("files")[0].TryGetProperty("url", out _));
    }

    [Fact]
    public async Task TheStoreIsDown_Is503_AndAReadyFileKeepsItsLink()
    {
        await UploadAsync(_userId, _bytes);
        await using var db = fixture.CreateContext(_userId);
        using var store = MediaFixture.CreateDeadStore();
        var controller = new MediaController(new MediaFiles(db, store, MediaFixture.CreateUser(_userId)),
            Options.Create(new MediaOptions()), NullLogger<MediaController>.Instance);

        var uploads = await controller.CreateUploads(new CreateUploadsRequest { Files = [File(_id, _bytes.Length)] });
        var confirm = await controller.Confirm(new MediaFilesRequest { Ids = [_id] });

        Assert.Equal(503, Assert.IsType<StatusCodeResult>(uploads.Result).StatusCode);
        Assert.Equal(503, Assert.IsType<StatusCodeResult>(confirm.Result).StatusCode);
        Assert.Single(await ReadLinksAsync(Client, _id));
    }

    [Fact]
    public async Task TheStore_RefusesEverythingButTheSignedRequest()
    {
        await UploadAsync(_userId, _bytes);
        var read = StorePath(Assert.Single(await ReadLinksAsync(Client, _id)).Url);
        var upload = StorePath((await UploadLinkAsync(Client, File(Guid.NewGuid(), 10))).Url!);
        var acl = new HttpRequestMessage(HttpMethod.Put, upload) { Content = new ByteArrayContent(_bytes), Headers = { { "x-amz-acl", "public-read" } } };
        var copy = new HttpRequestMessage(HttpMethod.Put, upload) { Headers = { { "x-amz-copy-source", read[..read.IndexOf('?')] } } };

        HttpResponseMessage[] responses =
        [
            await fixture.Store.GetAsync(read[..read.IndexOf('?')]), // no signature
            await fixture.Store.GetAsync(read.Replace(_id.ToString(), Guid.NewGuid().ToString())),
            await fixture.Store.GetAsync(read.Replace("X-Amz-Expires=", "X-Amz-Expires=9")),
            await fixture.Store.PutAsync(read, new ByteArrayContent(_bytes)),
            await fixture.Store.DeleteAsync(upload),
            await fixture.Store.GetAsync("/media?list-type=2"),
            await fixture.Store.GetAsync("/"),
            await fixture.Store.SendAsync(acl),
            await fixture.Store.SendAsync(copy),
        ];

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode));
    }
}
