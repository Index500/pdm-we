using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pdm.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class Umbenennen : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FileName",
                table: "document_versions",
                type: "character varying(260)",
                maxLength: 260,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FolderPath",
                table: "document_versions",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            // Bestand: bisher hatte jede Version den Namen des Dokuments (umbenannt wurde nie)
            migrationBuilder.Sql("""
                UPDATE document_versions AS v
                SET "FolderPath" = d."FolderPath", "FileName" = d."FileName"
                FROM documents AS d
                WHERE d."Id" = v."DocumentId";
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FileName",
                table: "document_versions");

            migrationBuilder.DropColumn(
                name: "FolderPath",
                table: "document_versions");
        }
    }
}
