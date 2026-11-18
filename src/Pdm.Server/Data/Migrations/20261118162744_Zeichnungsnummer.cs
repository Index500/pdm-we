using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pdm.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class Zeichnungsnummer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "field_definitions",
                columns: new[] { "Key", "ClassId", "HiCadTarget", "InventorTarget", "Label", "Level", "Options", "Required", "SortOrder", "Source", "SourceField", "Type" },
                values: new object[] { "zeichnungsnummer", null, null, "Design Tracking Properties|Part Number", "Zeichnungsnummer", "Document", null, false, 55, "Pdm", "DrawingNumber", "Text" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "field_definitions",
                keyColumn: "Key",
                keyValue: "zeichnungsnummer");
        }
    }
}
