using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pdm.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class BlattVorschau : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PreviewHash",
                table: "document_sheets",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PreviewHash",
                table: "document_sheets");
        }
    }
}
