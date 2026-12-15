using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JobTracker.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class FoundJobWorkplace : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Remote",
                table: "FoundJobs");

            migrationBuilder.AddColumn<string>(
                name: "Workplace",
                table: "SearchSettings",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Workplace",
                table: "FoundJobs",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.UpdateData(
                table: "SearchSettings",
                keyColumn: "Id",
                keyValue: 1,
                column: "Workplace",
                value: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Workplace",
                table: "SearchSettings");

            migrationBuilder.DropColumn(
                name: "Workplace",
                table: "FoundJobs");

            migrationBuilder.AddColumn<bool>(
                name: "Remote",
                table: "FoundJobs",
                type: "INTEGER",
                nullable: true);
        }
    }
}
