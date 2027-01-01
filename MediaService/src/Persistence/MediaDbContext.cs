using Microsoft.EntityFrameworkCore;
using SaveApp.Media.Files;
using SaveApp.Users;

namespace SaveApp.Media.Persistence;

public sealed class MediaDbContext(DbContextOptions<MediaDbContext> options, ICurrentUser currentUser) : DbContext(options)
{
    /// <summary>The Postgres schema this service owns; only it reads or writes there.</summary>
    public const string Schema = "media";

    public DbSet<MediaFile> Files => Set<MediaFile>();

    private string CurrentUserId => currentUser.UserId;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<MediaFile>(e =>
        {
            e.ToTable("files");
            // The client picks the id, so the same one from two users is two files.
            e.HasKey(x => new { x.UserId, x.Id });
            e.Property(x => x.UserId).HasColumnName("user_id");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.ContentType).HasColumnName("content_type");
            e.Property(x => x.Size).HasColumnName("size");
            e.Property(x => x.Status).HasColumnName("status").HasConversion<string>();
            e.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("now()");
            e.Property(x => x.UnusedSince).HasColumnName("unused_since").HasDefaultValueSql("now()");

            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });
    }
}
