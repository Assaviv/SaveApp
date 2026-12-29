using Microsoft.EntityFrameworkCore;
using SaveApp.Search.Cards;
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

        // The owner's table: no migration here, and the role may only reference it (Postgres/init/30-search.sh).
        modelBuilder.Entity<CollectionsCard>().ToTable("cards", "collections", t => t.ExcludeFromMigrations());

        modelBuilder.Entity<CardEmbedding>(e =>
        {
            e.ToTable("card_embeddings");
            e.HasKey(c => c.CardId);
            e.Property(c => c.CardId).HasColumnName("card_id");
            e.Property(c => c.UserId).HasColumnName("user_id");
            e.Property(c => c.Version).HasColumnName("version");
            e.Property(c => c.Embedding).HasColumnName("embedding").HasColumnType("vector(768)");
            e.Property(c => c.TextHash).HasColumnName("text_hash");
            // No vector index: a search scans one user's rows, through this one.
            e.HasIndex(c => c.UserId);
            // Deleting a card (or its collection) deletes its vector, and a late event can't store one for a deleted card.
            e.HasOne<CollectionsCard>().WithOne().HasForeignKey<CardEmbedding>(c => c.CardId).OnDelete(DeleteBehavior.Cascade);

            e.HasQueryFilter(c => c.UserId == CurrentUserId);
        });
    }
}
