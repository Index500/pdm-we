using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pdm.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class RevisionChangeNote : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ChangeNote",
                table: "document_versions",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ChangeNote",
                table: "document_versions");
        }
    }
}
