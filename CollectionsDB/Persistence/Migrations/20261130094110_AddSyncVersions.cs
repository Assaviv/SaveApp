using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace CollectionsDB.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSyncVersions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "version",
                table: "collections",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "version",
                table: "cards",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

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
                    UserId = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tombstones", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_collections_UserId_version",
                table: "collections",
                columns: new[] { "UserId", "version" });

            migrationBuilder.CreateIndex(
                name: "IX_cards_UserId_version",
                table: "cards",
                columns: new[] { "UserId", "version" });

            migrationBuilder.CreateIndex(
                name: "IX_tombstones_UserId_version",
                table: "tombstones",
                columns: new[] { "UserId", "version" });

            // Invisible to EF: per-user counter, plus triggers that stamp versions and write tombstones.
            // The counter row lock serializes one user's writes until commit, so commit order = version order.
            migrationBuilder.Sql("""
                CREATE TABLE user_versions (user_id text PRIMARY KEY, version bigint NOT NULL);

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

                CREATE FUNCTION write_tombstone() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    INSERT INTO tombstones ("UserId", kind, entity_id, collection_id, version)
                    -- to_jsonb: collections have no CollectionId column, and plpgsql rejects OLD."CollectionId" there.
                    VALUES (OLD."UserId", TG_ARGV[0], OLD."Id", to_jsonb(OLD) ->> 'CollectionId',
                            next_user_version(OLD."UserId"));
                    RETURN OLD;
                END $$;

                CREATE TRIGGER collections_version BEFORE INSERT OR UPDATE ON collections
                    FOR EACH ROW EXECUTE FUNCTION stamp_version();
                CREATE TRIGGER cards_version BEFORE INSERT OR UPDATE ON cards
                    FOR EACH ROW EXECUTE FUNCTION stamp_version();
                CREATE TRIGGER collections_tombstone AFTER DELETE ON collections
                    FOR EACH ROW EXECUTE FUNCTION write_tombstone('collection');
                CREATE TRIGGER cards_tombstone AFTER DELETE ON cards
                    FOR EACH ROW EXECUTE FUNCTION write_tombstone('card');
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
                DROP FUNCTION write_tombstone();
                DROP FUNCTION stamp_version();
                DROP FUNCTION next_user_version(text);
                DROP TABLE user_versions;
                """);

            migrationBuilder.DropTable(
                name: "tombstones");

            migrationBuilder.DropIndex(
                name: "IX_collections_UserId_version",
                table: "collections");

            migrationBuilder.DropIndex(
                name: "IX_cards_UserId_version",
                table: "cards");

            migrationBuilder.DropColumn(
                name: "version",
                table: "collections");

            migrationBuilder.DropColumn(
                name: "version",
                table: "cards");
        }
    }
}
