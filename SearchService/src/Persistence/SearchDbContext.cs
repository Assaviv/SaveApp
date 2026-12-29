using Microsoft.EntityFrameworkCore;
using SaveApp.Search.Embeddings;
using SaveApp.Users;

namespace SaveApp.Search.Persistence;

public sealed class SearchDbContext(DbContextOptions<SearchDbContext> options, ICurrentUser currentUser) : DbContext(options)
{
    /// <summary>The Postgres schema this service owns; only it reads or writes there.</summary>
    public const string Schema = "search";

    public DbSet<CardEmbedding> CardEmbeddings => Set<CardEmbedding>();

    private string CurrentUserId => currentUser.UserId;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        // The shared DB's init script creates the extension in public; this IF NOT EXISTS no-op keeps a bare dev DB working.
        modelBuilder.HasPostgresExtension("vector");

        modelBuilder.Entity<CardEmbedding>(e =>
        {
            e.ToTable("card_embeddings");
            e.HasKey(x => x.CardId);
            e.Property(x => x.CardId).HasColumnName("card_id");
            // Search reads only this user's rows through this index and ranks them exactly.
            e.Property(x => x.UserId).HasColumnName("user_id");
            e.HasIndex(x => x.UserId);
            e.Property(x => x.Version).HasColumnName("version");
            e.Property(x => x.Embedding).HasColumnName("embedding").HasColumnType($"vector({EmbeddingService.Dimensions})");
            e.Property(x => x.TextHash).HasColumnName("text_hash");
            e.Property(x => x.DeletedAt).HasColumnName("deleted_at");

            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });
    }
}
