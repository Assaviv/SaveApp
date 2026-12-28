using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SaveApp.Contracts;
using SaveApp.Search.Cards;
using SaveApp.Users;

namespace SaveApp.Search.Persistence;

public sealed class SearchDbContext(DbContextOptions<SearchDbContext> options, ICurrentUser currentUser) : DbContext(options)
{
    /// <summary>The Postgres schema this service owns; only it reads or writes there.</summary>
    public const string Schema = "search";

    public DbSet<IndexedCard> Cards => Set<IndexedCard>();

    private string CurrentUserId => currentUser.UserId;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        // The shared DB's init script creates the extension in public; this IF NOT EXISTS no-op keeps a bare dev DB working.
        modelBuilder.HasPostgresExtension("vector");

        modelBuilder.Entity<IndexedCard>(e =>
        {
            e.ToTable("cards", t => t.HasCheckConstraint("CK_cards_card_or_tombstone",
                "(card IS NOT NULL AND embedding IS NOT NULL AND deleted_at IS NULL) OR " +
                "(card IS NULL AND embedding IS NULL AND deleted_at IS NOT NULL)"));
            // No vector index: a search scans one user's rows, through this key.
            e.HasKey(c => new { c.UserId, c.CardId });
            e.Property(c => c.UserId).HasColumnName("user_id");
            e.Property(c => c.CardId).HasColumnName("card_id");
            e.Property(c => c.Version).HasColumnName("version");
            e.Property(c => c.Card).HasColumnName("card").HasColumnType("jsonb").HasConversion(
                card => JsonSerializer.Serialize(card, CardJson.Options),
                json => JsonSerializer.Deserialize<CardResponse>(json, CardJson.Options)!);
            e.Property(c => c.Embedding).HasColumnName("embedding").HasColumnType("vector(768)");
            e.Property(c => c.DeletedAt).HasColumnName("deleted_at");
            // The daily purge deletes by age; only tombstones are in it.
            e.HasIndex(c => c.DeletedAt).HasFilter("deleted_at IS NOT NULL");

            e.HasQueryFilter(c => c.UserId == CurrentUserId);
        });
    }

    /// <summary>Deletes old tombstones of all users: a system job with no current user, so it skips the query filter.</summary>
    public Task<int> PurgeTombstonesAsync(int retentionDays, CancellationToken cancellationToken)
    {
        var limit = DateTimeOffset.UtcNow.AddDays(-retentionDays);
        return Cards.IgnoreQueryFilters().Where(c => c.DeletedAt < limit).ExecuteDeleteAsync(cancellationToken);
    }
}
