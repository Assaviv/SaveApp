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
                name: "card_embeddings",
                schema: "search",
                columns: table => new
                {
                    card_id = table.Column<string>(type: "text", nullable: false),
                    user_id = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    embedding = table.Column<Vector>(type: "vector(768)", nullable: false),
                    text_hash = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_card_embeddings", x => x.card_id);
                    table.ForeignKey(
                        name: "FK_card_embeddings_cards_card_id",
                        column: x => x.card_id,
                        principalSchema: "collections",
                        principalTable: "cards",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_card_embeddings_user_id",
                schema: "search",
                table: "card_embeddings",
                column: "user_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "card_embeddings",
                schema: "search");
        }
    }
}
