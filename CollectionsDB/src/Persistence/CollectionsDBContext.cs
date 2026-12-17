using Microsoft.EntityFrameworkCore.ChangeTracking;
using System.Text.Json;
using SaveApp.Users;
using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;
using CollectionsDB.Domain.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SaveApp.Contracts;

namespace CollectionsDB.Persistence;

public sealed class CollectionsDBContext : DbContext
{
    private const string UserIdProperty = "UserId";

    public DbSet<Collection> Collections => Set<Collection>();
    public DbSet<Card> Cards => Set<Card>();
    public DbSet<CardEmbedding> CardEmbeddings => Set<CardEmbedding>();
    public DbSet<Tombstone> Tombstones => Set<Tombstone>();

    private readonly ICurrentUser _currentUser;

    private string CurrentUserId => _currentUser.UserId;

    public CollectionsDBContext(DbContextOptions<CollectionsDBContext> options, ICurrentUser currentUser)
        : base(options)
    {
        _currentUser = currentUser;
    }

    /// <summary>The Postgres schema this service owns; only it reads or writes there.</summary>
    public const string Schema = "collections";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        // The shared DB's init script creates the extension in public; this IF NOT EXISTS no-op keeps a bare dev DB working.
        modelBuilder.HasPostgresExtension("vector");

        modelBuilder.Entity<Collection>(e =>
        {
            e.ToTable("collections");
            e.HasKey(c => c.Id);
            e.Property(c => c.Title).IsRequired();
            e.Property(c => c.Description).IsRequired();
            e.Property(c => c.Emoji).IsRequired();
            e.Property(c => c.UserId).IsRequired();
            e.Property(c => c.Kind)
                .HasConversion<string>()
                .HasDefaultValue(CollectionKind.NORMAL)
                .HasSentinel(CollectionKind.NORMAL)
                .IsRequired();

            // At most one inbox per user.
            // Named index so EF keeps it separate from the (UserId, version) index below.
            e.HasIndex(c => c.UserId, "IX_collections_UserId_Inbox")
                .IsUnique()
                .HasFilter("\"Kind\" = 'INBOX'");

            // Insertion order of collections, sent to clients so every device shows the same order.
            e.Property(c => c.Ordinal).ValueGeneratedOnAdd().UseIdentityByDefaultColumn();

            MapVersion(e.Property(c => c.Version));
            MapTimestamps(e.Property(c => c.CreatedAt), e.Property(c => c.UpdatedAt));
            // Also serves plain UserId lookups, so there is no separate UserId index.
            e.HasIndex(c => new { c.UserId, c.Version });

            e.HasQueryFilter(c => c.UserId == CurrentUserId);
        });

        modelBuilder.Entity<Card>(e =>
        {
            e.ToTable("cards");
            e.HasKey(c => c.Id);
            e.Property(c => c.CollectionId).IsRequired();
            // "C" = byte order, the same order JavaScript and IndexedDB use for rank strings.
            e.Property(c => c.Rank).IsRequired().UseCollation("C");
            e.Property(c => c.Value).HasColumnType("jsonb")
                // By content: EF compares a JsonElement by reference, so an identical PUT bumped the version and sent CARD_UPDATED.
                .Metadata.SetValueComparer(new ValueComparer<JsonElement?>(
                    (a, b) => a.HasValue == b.HasValue && (!a.HasValue || JsonElement.DeepEquals(a.Value, b.Value)),
                    v => v.HasValue ? v.Value.GetRawText().GetHashCode() : 0,
                    v => v));
            e.Property(c => c.CardType).HasConversion<string>();   // stores "STORY" instead of 1

            // Denormalized owner so the filter is a plain column compare, not a join.
            // Shadow property: no change needed in the Card model.
            e.Property<string>(UserIdProperty).IsRequired();

            // The embedding lives in card_embeddings, not on this table.
            e.Ignore(c => c.Embedding);

            // One index range scan loads a whole collection, already in order.
            e.HasIndex(c => new { c.CollectionId, c.Rank });

            MapVersion(e.Property(c => c.Version));
            MapTimestamps(e.Property(c => c.CreatedAt), e.Property(c => c.UpdatedAt));
            e.HasIndex(UserIdProperty, nameof(Card.Version));

            e.HasOne<Collection>()
                .WithMany(c => c.Cards)
                .HasForeignKey(c => c.CollectionId)
                .OnDelete(DeleteBehavior.Cascade);

            e.HasQueryFilter(c => EF.Property<string>(c, UserIdProperty) == CurrentUserId);
        });

        modelBuilder.Entity<CardEmbedding>(e =>
        {
            e.ToTable("card_embeddings");
            e.HasKey(x => x.CardId);
            e.Property(x => x.Embedding).HasColumnType("vector(768)").IsRequired();

            // Denormalized owner, like on cards: search reads only this user's rows through the
            // UserId index and ranks them exactly.
            e.Property<string>(UserIdProperty).IsRequired();
            e.HasIndex(UserIdProperty);

            e.HasOne(x => x.Card)
                .WithOne()
                .HasForeignKey<CardEmbedding>(x => x.CardId)
                .OnDelete(DeleteBehavior.Cascade);

            e.HasQueryFilter(x => EF.Property<string>(x, UserIdProperty) == CurrentUserId);
        });

        // Rows come only from the AFTER DELETE trigger, so StampOwner never sees them.
        modelBuilder.Entity<Tombstone>(e =>
        {
            e.ToTable("tombstones", t => t.HasCheckConstraint("CK_tombstones_kind", "kind IN ('card', 'collection')"));
            e.HasKey(t => t.Id);
            e.Property(t => t.Id).HasColumnName("id").UseSerialColumn();
            e.Property(t => t.Kind).HasColumnName("kind").IsRequired();
            e.Property(t => t.EntityId).HasColumnName("entity_id").IsRequired();
            e.Property(t => t.CollectionId).HasColumnName("collection_id");
            e.Property(t => t.Version).HasColumnName("version");
            e.Property(t => t.DeletedAt).HasColumnName("deleted_at").HasDefaultValueSql("now()").ValueGeneratedOnAdd();
            e.Property<string>(UserIdProperty).IsRequired();
            e.HasIndex(UserIdProperty, nameof(Tombstone.Version));
            // The daily purge deletes by age.
            e.HasIndex(t => t.DeletedAt);
            e.HasQueryFilter(t => EF.Property<string>(t, UserIdProperty) == CurrentUserId);
        });
    }

    // The version triggers and user_versions table are raw SQL in Persistence/Sql/sync_versioning.sql, run at startup; EF can't see them.
    private static void MapVersion(PropertyBuilder<long> version)
    {
        version.HasColumnName("version").HasDefaultValue(0L).ValueGeneratedOnAddOrUpdate();
        version.Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);
        version.Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);
    }

    // created_at: the value set on create, or now() when it is left at default. Never written on update, so
    // UpdateCardAsync's SetValues can't change it. updated_at: stamped by the version trigger, read-only like version.
    private static void MapTimestamps(PropertyBuilder<DateTimeOffset> createdAt, PropertyBuilder<DateTimeOffset> updatedAt)
    {
        createdAt.HasColumnName("created_at").HasDefaultValueSql("now()");
        createdAt.Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);

        updatedAt.HasColumnName("updated_at").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
        updatedAt.Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);
        updatedAt.Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);
    }

    // Stamp the owner on every new row so no repository method can forget it.
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampOwner();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampOwner();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void StampOwner()
    {
        foreach (var entry in ChangeTracker.Entries().Where(e => e.State == EntityState.Added))
        {
            switch (entry.Entity)
            {
                case Collection collection:
                    collection.UserId = CurrentUserId;
                    break;
                case Card:
                case CardEmbedding:
                    entry.Property(UserIdProperty).CurrentValue = CurrentUserId;
                    break;
            }
        }
    }
}
