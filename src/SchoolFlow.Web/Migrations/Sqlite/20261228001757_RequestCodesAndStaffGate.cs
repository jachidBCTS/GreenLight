using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SchoolFlow.Web.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class RequestCodesAndStaffGate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "HideTraining",
                table: "Users",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "StaffConfirmedAt",
                table: "Users",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PublicId",
                table: "Runs",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SubmittedByEmail",
                table: "Runs",
                type: "TEXT",
                maxLength: 320,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SubmittedByName",
                table: "Runs",
                type: "TEXT",
                maxLength: 300,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTime>(
                name: "AwayAlertAt",
                table: "ApprovalTasks",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "StaffExceptions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Email = table.Column<string>(type: "TEXT", maxLength: 320, nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 320, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StaffExceptions", x => x.Id);
                });

            // Queue #163: requests from before get their random code here, one each, before the index that keeps codes apart.
            migrationBuilder.Sql("""
                UPDATE "Runs" SET "PublicId" = lower(hex(randomblob(16)));
                """);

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
                name: "IX_Runs_PublicId",
                table: "Runs");

            migrationBuilder.DropIndex(
                name: "IX_Runs_SubmittedByEmail",
                table: "Runs");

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
        }
    }
}
