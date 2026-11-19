using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pdm.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class Auftragsnummer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "field_definitions",
                keyColumn: "Key",
                keyValue: "projektnummer",
                columns: new[] { "HiCadTarget", "InventorTarget" },
                values: new object[] { null, null });

            migrationBuilder.InsertData(
                table: "field_definitions",
                columns: new[] { "Key", "ClassId", "HiCadTarget", "InventorTarget", "Label", "Level", "Options", "Required", "SortOrder", "Source", "SourceField", "Type" },
                values: new object[] { "auftragsnummer", null, "Szene:_SZNATTRS05", "Design Tracking Properties|Project", "Auftragsnummer", "Document", null, false, 11, "Manual", "Number", "Text" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "field_definitions",
                keyColumn: "Key",
                keyValue: "auftragsnummer");

            migrationBuilder.UpdateData(
                table: "field_definitions",
                keyColumn: "Key",
                keyValue: "projektnummer",
                columns: new[] { "HiCadTarget", "InventorTarget" },
                values: new object[] { "Szene:_SZNATTRS05", "Design Tracking Properties|Project" });
        }
    }
}
