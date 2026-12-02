using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SchoolFlow.Web.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class RunMemos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MemoId",
                table: "PdfExports",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "RunMemos",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    RunId = table.Column<int>(type: "int", nullable: false),
                    NodeId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ReviewedBy = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: true),
                    ReviewedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RunMemos", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PdfExports_MemoId",
                table: "PdfExports",
                column: "MemoId");

            migrationBuilder.CreateIndex(
                name: "IX_RunMemos_RunId",
                table: "RunMemos",
                column: "RunId");

            migrationBuilder.AddForeignKey(
                name: "FK_PdfExports_RunMemos_MemoId",
                table: "PdfExports",
                column: "MemoId",
                principalTable: "RunMemos",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PdfExports_RunMemos_MemoId",
                table: "PdfExports");

            migrationBuilder.DropTable(
                name: "RunMemos");

            migrationBuilder.DropIndex(
                name: "IX_PdfExports_MemoId",
                table: "PdfExports");

            migrationBuilder.DropColumn(
                name: "MemoId",
                table: "PdfExports");
        }
    }
}
