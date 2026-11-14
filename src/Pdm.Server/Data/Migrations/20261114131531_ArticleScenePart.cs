using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pdm.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class ArticleScenePart : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_articles_MainDocumentId",
                table: "articles");

            migrationBuilder.AddColumn<string>(
                name: "Material",
                table: "articles",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ScenePosition",
                table: "articles",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_articles_MainDocumentId",
                table: "articles",
                column: "MainDocumentId",
                unique: true,
                filter: "\"ScenePosition\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_articles_MainDocumentId_ScenePosition",
                table: "articles",
                columns: new[] { "MainDocumentId", "ScenePosition" },
                unique: true,
                filter: "\"ScenePosition\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_articles_MainDocumentId",
                table: "articles");

            migrationBuilder.DropIndex(
                name: "IX_articles_MainDocumentId_ScenePosition",
                table: "articles");

            migrationBuilder.DropColumn(
                name: "Material",
                table: "articles");

            migrationBuilder.DropColumn(
                name: "ScenePosition",
                table: "articles");

            migrationBuilder.CreateIndex(
                name: "IX_articles_MainDocumentId",
                table: "articles",
                column: "MainDocumentId",
                unique: true);
        }
    }
}
