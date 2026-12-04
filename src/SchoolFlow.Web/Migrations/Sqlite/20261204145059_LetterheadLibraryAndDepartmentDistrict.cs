using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SchoolFlow.Web.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class LetterheadLibraryAndDepartmentDistrict : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "LetterheadId",
                table: "Workflows",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "District",
                table: "Departments",
                type: "TEXT",
                maxLength: 40,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Letterheads",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    ContentType = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    FileName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Data = table.Column<byte[]>(type: "BLOB", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 320, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Letterheads", x => x.Id);
                });

            // Queue #72: each form's own letterhead moves into the library (one entry per different picture,
            // named after the first form that used it; it keeps that form's id so the forms can point to it).
            migrationBuilder.Sql(@"INSERT INTO Letterheads (Id, Name, ContentType, FileName, Data, UpdatedAt, UpdatedBy)
SELECT f.WorkflowId, w.Name, f.ContentType, f.FileName, f.Data, f.UpdatedAt, f.UpdatedBy
FROM FormImages f JOIN Workflows w ON w.Id = f.WorkflowId
WHERE NOT EXISTS (SELECT 1 FROM FormImages e JOIN Workflows x ON x.Id = e.WorkflowId WHERE e.WorkflowId < f.WorkflowId AND e.Data = f.Data);");
            migrationBuilder.Sql(@"UPDATE Workflows SET LetterheadId = (SELECT MIN(e.WorkflowId) FROM FormImages f JOIN FormImages e ON e.Data = f.Data JOIN Workflows x ON x.Id = e.WorkflowId WHERE f.WorkflowId = Workflows.Id)
WHERE Id IN (SELECT WorkflowId FROM FormImages);");

            migrationBuilder.DropTable(
                name: "FormImages");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Letterheads");

            migrationBuilder.DropColumn(
                name: "LetterheadId",
                table: "Workflows");

            migrationBuilder.DropColumn(
                name: "District",
                table: "Departments");

            migrationBuilder.CreateTable(
                name: "FormImages",
                columns: table => new
                {
                    WorkflowId = table.Column<int>(type: "INTEGER", nullable: false),
                    ContentType = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    Data = table.Column<byte[]>(type: "BLOB", nullable: false),
                    FileName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 320, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FormImages", x => x.WorkflowId);
                });
        }
    }
}
