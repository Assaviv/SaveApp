using System;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;
using Pgvector;

#nullable disable

namespace CollectionsDB.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:vector", ",,");

            migrationBuilder.CreateTable(
                name: "collections",
                columns: table => new
                {
                    Id = table.Column<string>(type: "text", nullable: false),
                    UserId = table.Column<string>(type: "text", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    Emoji = table.Column<string>(type: "text", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false, defaultValue: "NORMAL"),
                    version = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                    Ordinal = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_collections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "tombstones",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.SerialColumn),
                    kind = table.Column<string>(type: "text", nullable: false),
                    entity_id = table.Column<string>(type: "text", nullable: false),
                    collection_id = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    UserId = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tombstones", x => x.id);
                    table.CheckConstraint("CK_tombstones_kind", "kind IN ('card', 'collection')");
                });

            migrationBuilder.CreateTable(
                name: "cards",
                columns: table => new
                {
                    Id = table.Column<string>(type: "text", nullable: false),
                    CollectionId = table.Column<string>(type: "text", nullable: false),
                    Key = table.Column<string>(type: "text", nullable: false),
                    Value = table.Column<JsonElement>(type: "jsonb", nullable: true),
                    CardType = table.Column<string>(type: "text", nullable: false),
                    IsFavorite = table.Column<bool>(type: "boolean", nullable: false),
                    IsArchived = table.Column<bool>(type: "boolean", nullable: false),
                    Rank = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    version = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                    UserId = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cards", x => x.Id);
                    table.ForeignKey(
                        name: "FK_cards_collections_CollectionId",
                        column: x => x.CollectionId,
                        principalTable: "collections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "card_embeddings",
                columns: table => new
                {
                    CardId = table.Column<string>(type: "text", nullable: false),
                    Embedding = table.Column<Vector>(type: "vector(768)", nullable: false),
                    UserId = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_card_embeddings", x => x.CardId);
                    table.ForeignKey(
                        name: "FK_card_embeddings_cards_CardId",
                        column: x => x.CardId,
                        principalTable: "cards",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_card_embeddings_UserId",
                table: "card_embeddings",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_cards_CollectionId_Rank",
                table: "cards",
                columns: new[] { "CollectionId", "Rank" });

            migrationBuilder.CreateIndex(
                name: "IX_cards_UserId_version",
                table: "cards",
                columns: new[] { "UserId", "version" });

            migrationBuilder.CreateIndex(
                name: "IX_collections_UserId_Inbox",
                table: "collections",
                column: "UserId",
                unique: true,
                filter: "\"Kind\" = 'INBOX'");

            migrationBuilder.CreateIndex(
                name: "IX_collections_UserId_version",
                table: "collections",
                columns: new[] { "UserId", "version" });

            migrationBuilder.CreateIndex(
                name: "IX_tombstones_deleted_at",
                table: "tombstones",
                column: "deleted_at");

            migrationBuilder.CreateIndex(
                name: "IX_tombstones_UserId_version",
                table: "tombstones",
                columns: new[] { "UserId", "version" });

            // Invisible to EF: per-user counter, plus triggers that stamp versions and write tombstones.
            // The counter row lock serializes one user's writes until commit, so commit order = version order.
            migrationBuilder.Sql("""
                -- purged_before: highest tombstone version the purge job deleted; a client syncing from below it must reset.
                CREATE TABLE user_versions (user_id text PRIMARY KEY, version bigint NOT NULL, purged_before bigint NOT NULL DEFAULT 0);

                CREATE FUNCTION next_user_version(uid text) RETURNS bigint LANGUAGE sql AS $$
                    INSERT INTO user_versions (user_id, version) VALUES (uid, 1)
                    ON CONFLICT (user_id) DO UPDATE SET version = user_versions.version + 1
                    RETURNING version;
                $$;

                CREATE FUNCTION stamp_version() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    NEW.version := next_user_version(NEW."UserId");
                    RETURN NEW;
                END $$;

                CREATE FUNCTION write_card_tombstone() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    INSERT INTO tombstones ("UserId", kind, entity_id, collection_id, version)
                    VALUES (OLD."UserId", 'card', OLD."Id", OLD."CollectionId", next_user_version(OLD."UserId"));
                    RETURN OLD;
                END $$;

                CREATE FUNCTION write_collection_tombstone() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    INSERT INTO tombstones ("UserId", kind, entity_id, collection_id, version)
                    VALUES (OLD."UserId", 'collection', OLD."Id", NULL, next_user_version(OLD."UserId"));
                    RETURN OLD;
                END $$;

                CREATE TRIGGER collections_version BEFORE INSERT OR UPDATE ON collections
                    FOR EACH ROW EXECUTE FUNCTION stamp_version();
                CREATE TRIGGER cards_version BEFORE INSERT OR UPDATE ON cards
                    FOR EACH ROW EXECUTE FUNCTION stamp_version();
                CREATE TRIGGER collections_tombstone AFTER DELETE ON collections
                    FOR EACH ROW EXECUTE FUNCTION write_collection_tombstone();
                CREATE TRIGGER cards_tombstone AFTER DELETE ON cards
                    FOR EACH ROW EXECUTE FUNCTION write_card_tombstone();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER cards_tombstone ON cards;
                DROP TRIGGER collections_tombstone ON collections;
                DROP TRIGGER cards_version ON cards;
                DROP TRIGGER collections_version ON collections;
                DROP FUNCTION write_card_tombstone();
                DROP FUNCTION write_collection_tombstone();
                DROP FUNCTION stamp_version();
                DROP FUNCTION next_user_version(text);
                DROP TABLE user_versions;
                """);

            migrationBuilder.DropTable(
                name: "card_embeddings");

            migrationBuilder.DropTable(
                name: "tombstones");

            migrationBuilder.DropTable(
                name: "cards");

            migrationBuilder.DropTable(
                name: "collections");
        }
    }
}
