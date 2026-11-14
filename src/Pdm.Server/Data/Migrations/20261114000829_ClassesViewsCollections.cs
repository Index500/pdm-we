using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pdm.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class ClassesViewsCollections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ClassId",
                table: "field_definitions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Options",
                table: "field_definitions",
                type: "character varying(1024)",
                maxLength: 1024,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Required",
                table: "field_definitions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Type",
                table: "field_definitions",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "ClassId",
                table: "documents",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "classes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Target = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Description = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    AutoRule = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_classes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "collections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Description = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    Owner = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Shared = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_collections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "views",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Owner = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Shared = table.Column<bool>(type: "boolean", nullable: false),
                    Query = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    ClassId = table.Column<Guid>(type: "uuid", nullable: true),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: true),
                    LockedOnly = table.Column<bool>(type: "boolean", nullable: false),
                    HiddenColumns = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_views", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "collection_items",
                columns: table => new
                {
                    CollectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    DocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                    AddedBy = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    AddedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_collection_items", x => new { x.CollectionId, x.DocumentId });
                    table.ForeignKey(
                        name: "FK_collection_items_collections_CollectionId",
                        column: x => x.CollectionId,
                        principalTable: "collections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_collection_items_documents_DocumentId",
                        column: x => x.DocumentId,
                        principalTable: "documents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.UpdateData(
                table: "field_definitions",
                keyColumn: "Key",
                keyValue: "benennung",
                columns: new[] { "ClassId", "Options", "Required", "Type" },
                values: new object[] { null, null, false, "Text" });

            migrationBuilder.UpdateData(
                table: "field_definitions",
                keyColumn: "Key",
                keyValue: "freigabedatum",
                columns: new[] { "ClassId", "Options", "Required", "Type" },
                values: new object[] { null, null, false, "Text" });

            migrationBuilder.UpdateData(
                table: "field_definitions",
                keyColumn: "Key",
                keyValue: "freigegebenvon",
                columns: new[] { "ClassId", "Options", "Required", "Type" },
                values: new object[] { null, null, false, "Text" });

            migrationBuilder.UpdateData(
                table: "field_definitions",
                keyColumn: "Key",
                keyValue: "index",
                columns: new[] { "ClassId", "Options", "Required", "Type" },
                values: new object[] { null, null, false, "Text" });

            migrationBuilder.UpdateData(
                table: "field_definitions",
                keyColumn: "Key",
                keyValue: "konstrukteur",
                columns: new[] { "ClassId", "Options", "Required", "Type" },
                values: new object[] { null, null, false, "Text" });

            migrationBuilder.UpdateData(
                table: "field_definitions",
                keyColumn: "Key",
                keyValue: "kunde",
                columns: new[] { "ClassId", "Options", "Required", "Type" },
                values: new object[] { null, null, false, "Text" });

            migrationBuilder.UpdateData(
                table: "field_definitions",
                keyColumn: "Key",
                keyValue: "projektbezeichnung",
                columns: new[] { "ClassId", "Options", "Required", "Type" },
                values: new object[] { null, null, false, "Text" });

            migrationBuilder.UpdateData(
                table: "field_definitions",
                keyColumn: "Key",
                keyValue: "projektnummer",
                columns: new[] { "ClassId", "Options", "Required", "Type" },
                values: new object[] { null, null, false, "Text" });

            migrationBuilder.UpdateData(
                table: "field_definitions",
                keyColumn: "Key",
                keyValue: "sachnummer",
                columns: new[] { "ClassId", "Options", "Required", "Type" },
                values: new object[] { null, null, false, "Text" });

            migrationBuilder.CreateIndex(
                name: "IX_field_definitions_ClassId",
                table: "field_definitions",
                column: "ClassId");

            migrationBuilder.CreateIndex(
                name: "IX_documents_ClassId",
                table: "documents",
                column: "ClassId");

            migrationBuilder.CreateIndex(
                name: "IX_classes_Name",
                table: "classes",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_collection_items_DocumentId",
                table: "collection_items",
                column: "DocumentId");

            migrationBuilder.AddForeignKey(
                name: "FK_documents_classes_ClassId",
                table: "documents",
                column: "ClassId",
                principalTable: "classes",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_field_definitions_classes_ClassId",
                table: "field_definitions",
                column: "ClassId",
                principalTable: "classes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_documents_classes_ClassId",
                table: "documents");

            migrationBuilder.DropForeignKey(
                name: "FK_field_definitions_classes_ClassId",
                table: "field_definitions");

            migrationBuilder.DropTable(
                name: "classes");

            migrationBuilder.DropTable(
                name: "collection_items");

            migrationBuilder.DropTable(
                name: "views");

            migrationBuilder.DropTable(
                name: "collections");

            migrationBuilder.DropIndex(
                name: "IX_field_definitions_ClassId",
                table: "field_definitions");

            migrationBuilder.DropIndex(
                name: "IX_documents_ClassId",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "ClassId",
                table: "field_definitions");

            migrationBuilder.DropColumn(
                name: "Options",
                table: "field_definitions");

            migrationBuilder.DropColumn(
                name: "Required",
                table: "field_definitions");

            migrationBuilder.DropColumn(
                name: "Type",
                table: "field_definitions");

            migrationBuilder.DropColumn(
                name: "ClassId",
                table: "documents");
        }
    }
}
