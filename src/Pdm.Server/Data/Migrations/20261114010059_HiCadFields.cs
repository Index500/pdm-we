using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pdm.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class HiCadFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "field_definitions",
                keyColumn: "Key",
                keyValue: "index",
                column: "HiCadTarget",
                value: "Szene:_SZNATTRS35");

            migrationBuilder.UpdateData(
                table: "field_definitions",
                keyColumn: "Key",
                keyValue: "kunde",
                column: "HiCadTarget",
                value: "Szene:_SZNATTRS29");

            migrationBuilder.UpdateData(
                table: "field_definitions",
                keyColumn: "Key",
                keyValue: "projektnummer",
                column: "HiCadTarget",
                value: "Szene:_SZNATTRS05");

            migrationBuilder.InsertData(
                table: "field_definitions",
                columns: new[] { "Key", "ClassId", "HiCadTarget", "InventorTarget", "Label", "Level", "Options", "Required", "SortOrder", "Source", "SourceField", "Type" },
                values: new object[] { "planinhalt", null, "Blatt:_SZNATTRS04", null, "Planinhalt", "Sheet", null, false, 45, "Manual", null, "Text" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "field_definitions",
                keyColumn: "Key",
                keyValue: "planinhalt");

            migrationBuilder.UpdateData(
                table: "field_definitions",
                keyColumn: "Key",
                keyValue: "index",
                column: "HiCadTarget",
                value: null);

            migrationBuilder.UpdateData(
                table: "field_definitions",
                keyColumn: "Key",
                keyValue: "kunde",
                column: "HiCadTarget",
                value: null);

            migrationBuilder.UpdateData(
                table: "field_definitions",
                keyColumn: "Key",
                keyValue: "projektnummer",
                column: "HiCadTarget",
                value: null);
        }
    }
}
