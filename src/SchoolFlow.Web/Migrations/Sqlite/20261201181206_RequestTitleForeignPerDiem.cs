using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SchoolFlow.Web.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class RequestTitleForeignPerDiem : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Title",
                table: "Runs",
                type: "TEXT",
                maxLength: 120,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "ForeignPerDiemRates",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Country = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Location = table.Column<string>(type: "TEXT", maxLength: 150, nullable: false),
                    SeasonStart = table.Column<int>(type: "INTEGER", nullable: false),
                    SeasonEnd = table.Column<int>(type: "INTEGER", nullable: false),
                    Lodging = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    Meals = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    EffectiveDate = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ForeignPerDiemRates", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ForeignPerDiemRates_Country",
                table: "ForeignPerDiemRates",
                column: "Country");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ForeignPerDiemRates");

            migrationBuilder.DropColumn(
                name: "Title",
                table: "Runs");
        }
    }
}
