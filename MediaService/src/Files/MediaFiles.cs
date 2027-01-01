using Microsoft.EntityFrameworkCore;
using SaveApp.Contracts;
using SaveApp.Media.Persistence;
using SaveApp.Users;

namespace SaveApp.Media.Files;

/// <summary>The user's files: every call can be repeated, and run at the same time as another one.</summary>
public sealed class MediaFiles(MediaDbContext db, FileStore store, ICurrentUser user)
{
    private static readonly TimeSpan UploadLinkLifetime = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan ReadLinkLifetime = TimeSpan.FromHours(1);

    /// <summary>Records the files (ids must differ, types already normalized), then gives a link for each one that isn't in the store yet.</summary>
    public async Task<List<UploadTarget>> CreateUploadsAsync(IReadOnlyCollection<UploadFile> files)
    {
        var userId = user.UserId;
        var ids = files.Select(f => f.Id).ToArray();
        var types = files.Select(f => f.ContentType).ToArray();
        var sizes = files.Select(f => f.Size).ToArray();

        // The row is written before the link is given, so no object is ever without one. A file that is READY stays readable.
        // ORDER BY: requests for the same files lock the rows in the same order, so they can't deadlock.
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO media.files (user_id, id, content_type, size, status)
            SELECT {userId}, f.id, f.content_type, f.size, 'PENDING'
            FROM unnest({ids}, {types}, {sizes}) AS f (id, content_type, size)
            ORDER BY f.id
            ON CONFLICT (user_id, id) DO UPDATE
            SET content_type = excluded.content_type, size = excluded.size, unused_since = now(),
                status = CASE WHEN files.status = 'READY' AND files.size = excluded.size THEN 'READY' ELSE 'PENDING' END
            """);

        var ready = await ConfirmAsync(ids);
        var expiresAt = DateTimeOffset.UtcNow + UploadLinkLifetime;
        return ids.Select(id => ready.Contains(id)
            ? new UploadTarget { Id = id, Ready = true }
            : new UploadTarget { Id = id, Ready = false, Url = store.UploadUrl(userId, id, expiresAt), ExpiresAt = expiresAt }).ToList();
    }

    /// <summary>Asks the store about each file, and returns the ids of those that are there with their declared size.</summary>
    public async Task<HashSet<Guid>> ConfirmAsync(IReadOnlyCollection<Guid> ids)
    {
        var userId = user.UserId;
        var files = await db.Files.AsNoTracking().Where(f => ids.Contains(f.Id) && f.Status != FileStatus.DELETING).ToListAsync();
        var storedSizes = await Task.WhenAll(files.Select(f => store.GetSizeAsync(userId, f.Id)));

        var ready = new HashSet<Guid>();
        foreach (var (file, storedSize) in files.Zip(storedSizes))
        {
            // The row may have changed while the store answered, so each update checks it again.
            var row = db.Files.Where(f => f.Id == file.Id && f.Size == file.Size && f.Status != FileStatus.DELETING);
            if (storedSize == file.Size)
            {
                var updated = await row.ExecuteUpdateAsync(s => s
                    .SetProperty(f => f.Status, FileStatus.READY)
                    .SetProperty(f => f.UnusedSince, _ => DateTimeOffset.UtcNow));
                if (updated == 1) ready.Add(file.Id);
            }
            else
            {
                // Same UnusedSince: no other confirm has found the file since we read the row.
                await row.Where(f => f.UnusedSince == file.UnusedSince)
                    .ExecuteUpdateAsync(s => s.SetProperty(f => f.Status, FileStatus.PENDING));
            }
        }

        return ready;
    }

    /// <summary>Links for the files that are READY; the others are left out.</summary>
    public async Task<List<ReadLink>> CreateReadLinksAsync(IReadOnlyCollection<Guid> ids)
    {
        var userId = user.UserId;
        var files = await db.Files.AsNoTracking().Where(f => ids.Contains(f.Id) && f.Status == FileStatus.READY).ToListAsync();
        var expiresAt = DateTimeOffset.UtcNow + ReadLinkLifetime;
        return files.Select(f => new ReadLink
        {
            Id = f.Id, Url = store.ReadUrl(userId, f.Id, f.ContentType, expiresAt), ExpiresAt = expiresAt
        }).ToList();
    }
}
