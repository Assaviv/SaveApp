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
            migrationBuilder.EnsureSchema(
                name: "collections");

            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:vector", ",,");

            migrationBuilder.CreateTable(
                name: "collections",
                schema: "collections",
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
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_collections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "tombstones",
                schema: "collections",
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
                schema: "collections",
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
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    UserId = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cards", x => x.Id);
                    table.ForeignKey(
                        name: "FK_cards_collections_CollectionId",
                        column: x => x.CollectionId,
                        principalSchema: "collections",
                        principalTable: "collections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "card_embeddings",
                schema: "collections",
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
                        principalSchema: "collections",
                        principalTable: "cards",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_card_embeddings_UserId",
                schema: "collections",
                table: "card_embeddings",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_cards_CollectionId_Rank",
                schema: "collections",
                table: "cards",
                columns: new[] { "CollectionId", "Rank" });

            migrationBuilder.CreateIndex(
                name: "IX_cards_UserId_version",
                schema: "collections",
                table: "cards",
                columns: new[] { "UserId", "version" });

            migrationBuilder.CreateIndex(
                name: "IX_collections_UserId_Inbox",
                schema: "collections",
                table: "collections",
                column: "UserId",
                unique: true,
                filter: "\"Kind\" = 'INBOX'");

            migrationBuilder.CreateIndex(
                name: "IX_collections_UserId_version",
                schema: "collections",
                table: "collections",
                columns: new[] { "UserId", "version" });

            migrationBuilder.CreateIndex(
                name: "IX_tombstones_deleted_at",
                schema: "collections",
                table: "tombstones",
                column: "deleted_at");

            migrationBuilder.CreateIndex(
                name: "IX_tombstones_UserId_version",
                schema: "collections",
                table: "tombstones",
                columns: new[] { "UserId", "version" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "card_embeddings",
                schema: "collections");

            migrationBuilder.DropTable(
                name: "tombstones",
                schema: "collections");

            migrationBuilder.DropTable(
                name: "cards",
                schema: "collections");

            migrationBuilder.DropTable(
                name: "collections",
                schema: "collections");
        }
    }
}
