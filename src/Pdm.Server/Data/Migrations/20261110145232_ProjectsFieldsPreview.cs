using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Pdm.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class ProjectsFieldsPreview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Fields",
                table: "documents",
                type: "text",
                nullable: false,
                defaultValue: "{}");  // leeres JSON-Objekt: bestehende Dokumente bleiben lesbar

            migrationBuilder.AddColumn<string>(
                name: "LatestPreviewHash",
                table: "documents",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ProjectId",
                table: "documents",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PreviewHash",
                table: "document_versions",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "field_definitions",
                columns: table => new
                {
                    Key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Label = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Level = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    SourceField = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    InventorTarget = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    HiCadTarget = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    SortOrder = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_field_definitions", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "projects",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Customer = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Attributes = table.Column<string>(type: "text", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_projects", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "field_definitions",
                columns: new[] { "Key", "HiCadTarget", "InventorTarget", "Label", "Level", "SortOrder", "Source", "SourceField" },
                values: new object[,]
                {
                    { "benennung", "Teil:$BB", "Inventor User Defined Properties|BENENNUNG3", "Inhalt / Benennung", "Document", 40, "Manual", null },
                    { "freigabedatum", null, "Design Tracking Properties|Engr Date Approved", "Freigabedatum", "Document", 70, "Pdm", "ReleasedAt" },
                    { "freigegebenvon", null, "Design Tracking Properties|Engr Approved By", "Freigegeben von", "Document", 80, "Pdm", "ReleasedBy" },
                    { "index", null, "Inventor User Defined Properties|CAK_INDEX", "Index", "Document", 60, "Pdm", "Revision" },
                    { "konstrukteur", null, "Design Tracking Properties|Designer", "Konstrukteur", "Document", 90, "Pdm", "CreatedBy" },
                    { "kunde", null, "Inventor User Defined Properties|BENENNUNG1", "Kunde", "Project", 20, "Project", "Customer" },
                    { "projektbezeichnung", null, "Inventor User Defined Properties|BENENNUNG2", "Projektbezeichnung", "Project", 30, "Project", "Name" },
                    { "projektnummer", null, "Design Tracking Properties|Project", "Projektnummer", "Project", 10, "Project", "Number" },
                    { "sachnummer", "Teil:$PDM_SACHNR", "Design Tracking Properties|Part Number", "Sachnummer", "Document", 50, "Manual", null }
                });

            migrationBuilder.CreateIndex(
                name: "IX_documents_ProjectId",
                table: "documents",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_projects_Number",
                table: "projects",
                column: "Number",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_documents_projects_ProjectId",
                table: "documents",
                column: "ProjectId",
                principalTable: "projects",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_documents_projects_ProjectId",
                table: "documents");

            migrationBuilder.DropTable(
                name: "field_definitions");

            migrationBuilder.DropTable(
                name: "projects");

            migrationBuilder.DropIndex(
                name: "IX_documents_ProjectId",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "Fields",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "LatestPreviewHash",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "ProjectId",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "PreviewHash",
                table: "document_versions");
        }
    }
}
