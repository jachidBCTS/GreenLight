using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SchoolFlow.Web.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class FasterPages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ApprovalTasks_DecidedBy",
                table: "ApprovalTasks");

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalTasks_DecidedBy_DecidedAt",
                table: "ApprovalTasks",
                columns: new[] { "DecidedBy", "DecidedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ApprovalTasks_DecidedBy_DecidedAt",
                table: "ApprovalTasks");

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalTasks_DecidedBy",
                table: "ApprovalTasks",
                column: "DecidedBy");
        }
    }
}
