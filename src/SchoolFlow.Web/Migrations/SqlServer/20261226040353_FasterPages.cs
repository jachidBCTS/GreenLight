using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SchoolFlow.Web.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class FasterPages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Runs_IsTest_CreatedAt",
                table: "Runs");

            migrationBuilder.DropIndex(
                name: "IX_ApprovalTasks_DecidedBy",
                table: "ApprovalTasks");

            migrationBuilder.DropIndex(
                name: "IX_ApprovalTasks_Status",
                table: "ApprovalTasks");

            migrationBuilder.CreateIndex(
                name: "IX_Runs_IsTest_CreatedAt",
                table: "Runs",
                columns: new[] { "IsTest", "CreatedAt" })
                .Annotation("SqlServer:Include", new[] { "WorkflowId", "WorkflowName", "DefinitionId", "Status", "DepartmentId", "DepartmentName", "UpdatedAt", "Title", "SubmitterName", "SubmitterEmail" });

            migrationBuilder.CreateIndex(
                name: "IX_Runs_LinksTo",
                table: "Runs",
                column: "LinksTo",
                filter: "[LinksTo] <> N''")
                .Annotation("SqlServer:Include", new[] { "Status", "IsTest" });

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalTasks_DecidedBy_DecidedAt",
                table: "ApprovalTasks",
                columns: new[] { "DecidedBy", "DecidedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalTasks_Status",
                table: "ApprovalTasks",
                column: "Status")
                .Annotation("SqlServer:Include", new[] { "RunId", "CreatedAt", "Title", "Assignees", "Extra", "ApprovedBy" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Runs_IsTest_CreatedAt",
                table: "Runs");

            migrationBuilder.DropIndex(
                name: "IX_Runs_LinksTo",
                table: "Runs");

            migrationBuilder.DropIndex(
                name: "IX_ApprovalTasks_DecidedBy_DecidedAt",
                table: "ApprovalTasks");

            migrationBuilder.DropIndex(
                name: "IX_ApprovalTasks_Status",
                table: "ApprovalTasks");

            migrationBuilder.CreateIndex(
                name: "IX_Runs_IsTest_CreatedAt",
                table: "Runs",
                columns: new[] { "IsTest", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalTasks_DecidedBy",
                table: "ApprovalTasks",
                column: "DecidedBy");

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalTasks_Status",
                table: "ApprovalTasks",
                column: "Status");
        }
    }
}
