using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pdm.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class Articles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ArticleId",
                table: "documents",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "articles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    PartNumber = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    StandardDesignation = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Revision = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: true),
                    MainDocumentId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ReleasedBy = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    ReleasedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_articles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_articles_projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_documents_ArticleId",
                table: "documents",
                column: "ArticleId");

            migrationBuilder.CreateIndex(
                name: "IX_articles_MainDocumentId",
                table: "articles",
                column: "MainDocumentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_articles_Number",
                table: "articles",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_articles_PartNumber",
                table: "articles",
                column: "PartNumber");

            migrationBuilder.CreateIndex(
                name: "IX_articles_ProjectId",
                table: "articles",
                column: "ProjectId");

            migrationBuilder.AddForeignKey(
                name: "FK_documents_articles_ArticleId",
                table: "documents",
                column: "ArticleId",
                principalTable: "articles",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_documents_articles_ArticleId",
                table: "documents");

            migrationBuilder.DropTable(
                name: "articles");

            migrationBuilder.DropIndex(
                name: "IX_documents_ArticleId",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "ArticleId",
                table: "documents");
        }
    }
}
