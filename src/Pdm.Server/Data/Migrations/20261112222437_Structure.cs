using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pdm.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class Structure : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LibraryKey",
                table: "articles",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "structure_items",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ParentVersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sort = table.Column<int>(type: "integer", nullable: false),
                    ChildDocumentId = table.Column<Guid>(type: "uuid", nullable: true),
                    ChildArticleId = table.Column<Guid>(type: "uuid", nullable: true),
                    Occurrences = table.Column<int>(type: "integer", nullable: false),
                    BomStructure = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ItemNumber = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    Quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    TotalQuantity = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_structure_items", x => x.Id);
                    table.ForeignKey(
                        name: "FK_structure_items_articles_ChildArticleId",
                        column: x => x.ChildArticleId,
                        principalTable: "articles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_structure_items_document_versions_ParentVersionId",
                        column: x => x.ParentVersionId,
                        principalTable: "document_versions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_structure_items_documents_ChildDocumentId",
                        column: x => x.ChildDocumentId,
                        principalTable: "documents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_articles_LibraryKey",
                table: "articles",
                column: "LibraryKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_structure_items_ChildArticleId",
                table: "structure_items",
                column: "ChildArticleId");

            migrationBuilder.CreateIndex(
                name: "IX_structure_items_ChildDocumentId",
                table: "structure_items",
                column: "ChildDocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_structure_items_ParentVersionId",
                table: "structure_items",
                column: "ParentVersionId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "structure_items");

            migrationBuilder.DropIndex(
                name: "IX_articles_LibraryKey",
                table: "articles");

            migrationBuilder.DropColumn(
                name: "LibraryKey",
                table: "articles");
        }
    }
}
