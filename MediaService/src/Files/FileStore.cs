using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;

namespace SaveApp.Media.Files;

/// <summary>The S3 store: signs links for clients and looks at objects. Uses only the S3 API, so the store can be replaced.</summary>
public sealed class FileStore(IOptions<MediaOptions> options) : IDisposable
{
    private const string Bucket = "media";

    private readonly AmazonS3Client _s3 = new(
        new BasicAWSCredentials(options.Value.Store.AccessKey, options.Value.Store.SecretKey),
        new AmazonS3Config
        {
            ServiceURL = options.Value.Store.Endpoint,
            AuthenticationRegion = "us-east-1", // part of the signature; the store accepts any
            ForcePathStyle = true,
            // The SDK's default checksums are AWS extras that other stores may refuse.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            // A store that is down should answer the client soon; the client retries.
            Timeout = TimeSpan.FromSeconds(5),
            MaxErrorRetry = 1
        });

    public async Task CreateBucketAsync()
    {
        try
        {
            await _s3.PutBucketAsync(Bucket);
        }
        catch (AmazonS3Exception e) when (e.ErrorCode is "BucketAlreadyOwnedByYou" or "BucketAlreadyExists")
        {
        }
    }

    /// <summary>The stored object's size, or null when there is none.</summary>
    /// <exception cref="StoreUnavailableException">The store didn't answer, or refused.</exception>
    public async Task<long?> GetSizeAsync(string userId, Guid id)
    {
        var key = Key(userId, id);
        try
        {
            return (await _s3.GetObjectMetadataAsync(Bucket, key)).ContentLength;
        }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (Exception e)
        {
            throw new StoreUnavailableException(e);
        }
    }

    public string UploadUrl(string userId, Guid id, DateTimeOffset expiresAt) =>
        Sign(new GetPreSignedUrlRequest { Verb = HttpVerb.PUT, Key = Key(userId, id) }, expiresAt);

    /// <summary>The link decides the type the file is served with, so the type sent with the upload doesn't matter.</summary>
    public string ReadUrl(string userId, Guid id, string contentType, DateTimeOffset expiresAt) =>
        Sign(new GetPreSignedUrlRequest
        {
            Verb = HttpVerb.GET, Key = Key(userId, id), ResponseHeaderOverrides = new ResponseHeaderOverrides { ContentType = contentType }
        }, expiresAt);

    public void Dispose() => _s3.Dispose();

    // Relative to the API base: the gateway's /api/files/media/** is the store.
    private string Sign(GetPreSignedUrlRequest request, DateTimeOffset expiresAt)
    {
        request.BucketName = Bucket;
        request.Expires = expiresAt.UtcDateTime;
        return "/files" + new Uri(_s3.GetPreSignedURL(request)).PathAndQuery;
    }

    // A user id with path segments could point into another user's folder. Keycloak's are UUIDs.
    private static string Key(string userId, Guid id) =>
        userId is "." or ".." || userId.AsSpan().ContainsAny('/', '\\')
            ? throw new UnauthorizedAccessException("The user id can't be used in an object key.")
            : $"{userId}/{id}";
}

public sealed class StoreUnavailableException(Exception cause) : Exception("The media store is unavailable.", cause);
