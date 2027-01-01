namespace SaveApp.Media.Files;

/// <summary>The record of one uploaded file. The bytes are in the store, under <c>userId/id</c>.</summary>
public class MediaFile
{
    public string UserId { get; set; } = "";
    public Guid Id { get; set; }
    public string ContentType { get; set; } = "";

    /// <summary>In bytes, as the client declared it. A file is ready only when the stored object has this size.</summary>
    public long Size { get; set; }

    public FileStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Since when no card uses the file; null while one does.</summary>
    public DateTimeOffset? UnusedSince { get; set; }
}

public enum FileStatus
{
    /// <summary>Not uploaded, or not confirmed yet.</summary>
    PENDING,
    READY,
    /// <summary>Being cleaned up: never confirmed or linked. Only a new upload brings it back.</summary>
    DELETING
}
