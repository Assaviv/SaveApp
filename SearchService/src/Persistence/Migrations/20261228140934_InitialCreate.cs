using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Pgvector;

#nullable disable

namespace SaveApp.Search.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "search");

            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:vector", ",,");

            migrationBuilder.CreateTable(
                name: "cards",
                schema: "search",
                columns: table => new
                {
                    user_id = table.Column<string>(type: "text", nullable: false),
                    card_id = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    card = table.Column<string>(type: "jsonb", nullable: true),
                    embedding = table.Column<Vector>(type: "vector(768)", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cards", x => new { x.user_id, x.card_id });
                    table.CheckConstraint("CK_cards_card_or_tombstone", "(card IS NOT NULL AND embedding IS NOT NULL AND deleted_at IS NULL) OR (card IS NULL AND embedding IS NULL AND deleted_at IS NOT NULL)");
                });

            migrationBuilder.CreateIndex(
                name: "IX_cards_deleted_at",
                schema: "search",
                table: "cards",
                column: "deleted_at",
                filter: "deleted_at IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "cards",
                schema: "search");
        }
    }
}
