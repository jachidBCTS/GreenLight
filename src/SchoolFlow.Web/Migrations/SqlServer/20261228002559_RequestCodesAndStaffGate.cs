using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SchoolFlow.Web.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class RequestCodesAndStaffGate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Runs_IsTest_CreatedAt",
                table: "Runs");

            migrationBuilder.DropIndex(
                name: "IX_ApprovalTasks_Status",
                table: "ApprovalTasks");

            migrationBuilder.AddColumn<bool>(
                name: "HideTraining",
                table: "Users",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "StaffConfirmedAt",
                table: "Users",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PublicId",
                table: "Runs",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SubmittedByEmail",
                table: "Runs",
                type: "nvarchar(320)",
                maxLength: 320,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SubmittedByName",
                table: "Runs",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTime>(
                name: "AwayAlertAt",
                table: "ApprovalTasks",
                type: "datetime2",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "StaffExceptions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Email = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: false),
                    Note = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StaffExceptions", x => x.Id);
                });

            // Queue #163: requests from before get their random code here, one each, before the index that keeps codes apart.
            migrationBuilder.Sql("""
                EXEC(N'UPDATE [Runs] SET [PublicId] = LOWER(REPLACE(CONVERT(nvarchar(36), NEWID()), ''-'', ''''))');
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Runs_IsTest_CreatedAt",
                table: "Runs",
                columns: new[] { "IsTest", "CreatedAt" })
                .Annotation("SqlServer:Include", new[] { "WorkflowId", "WorkflowName", "DefinitionId", "Status", "DepartmentId", "DepartmentName", "UpdatedAt", "Title", "SubmitterName", "SubmitterEmail", "PublicId" });

            migrationBuilder.CreateIndex(
                name: "IX_Runs_PublicId",
                table: "Runs",
                column: "PublicId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Runs_SubmittedByEmail",
                table: "Runs",
                column: "SubmittedByEmail");

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalTasks_Status",
                table: "ApprovalTasks",
                column: "Status")
                .Annotation("SqlServer:Include", new[] { "RunId", "CreatedAt", "Title", "Assignees", "Extra", "ApprovedBy", "DecidedAt", "DecidedBy" });

            migrationBuilder.CreateIndex(
                name: "IX_StaffExceptions_Email",
                table: "StaffExceptions",
                column: "Email",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "StaffExceptions");

            migrationBuilder.DropIndex(
                name: "IX_Runs_IsTest_CreatedAt",
                table: "Runs");

            migrationBuilder.DropIndex(
                name: "IX_Runs_PublicId",
                table: "Runs");

            migrationBuilder.DropIndex(
                name: "IX_Runs_SubmittedByEmail",
                table: "Runs");

            migrationBuilder.DropIndex(
                name: "IX_ApprovalTasks_Status",
                table: "ApprovalTasks");

            migrationBuilder.DropColumn(
                name: "HideTraining",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "StaffConfirmedAt",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "PublicId",
                table: "Runs");

            migrationBuilder.DropColumn(
                name: "SubmittedByEmail",
                table: "Runs");

            migrationBuilder.DropColumn(
                name: "SubmittedByName",
                table: "Runs");

            migrationBuilder.DropColumn(
                name: "AwayAlertAt",
                table: "ApprovalTasks");

            migrationBuilder.CreateIndex(
                name: "IX_Runs_IsTest_CreatedAt",
                table: "Runs",
                columns: new[] { "IsTest", "CreatedAt" })
                .Annotation("SqlServer:Include", new[] { "WorkflowId", "WorkflowName", "DefinitionId", "Status", "DepartmentId", "DepartmentName", "UpdatedAt", "Title", "SubmitterName", "SubmitterEmail" });

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalTasks_Status",
                table: "ApprovalTasks",
                column: "Status")
                .Annotation("SqlServer:Include", new[] { "RunId", "CreatedAt", "Title", "Assignees", "Extra", "ApprovedBy" });
        }
    }
}
