using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JobTracker.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class JobSearch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SearchSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    Keywords = table.Column<string>(type: "TEXT", nullable: false),
                    Locations = table.Column<string>(type: "TEXT", nullable: false),
                    Exclude = table.Column<string>(type: "TEXT", nullable: false),
                    CheckEveryHours = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SearchSettings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WatchedCompanies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Board = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    Slug = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    CareersUrl = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    AddedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastCheckedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastError = table.Column<string>(type: "TEXT", nullable: true),
                    LastJobCount = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WatchedCompanies", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FoundJobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WatchedCompanyId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ExternalId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Company = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Role = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    Location = table.Column<string>(type: "TEXT", nullable: true),
                    Remote = table.Column<bool>(type: "INTEGER", nullable: true),
                    Url = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    PostedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Snippet = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    FoundUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    State = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    JobId = table.Column<Guid>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundJobs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FoundJobs_WatchedCompanies_WatchedCompanyId",
                        column: x => x.WatchedCompanyId,
                        principalTable: "WatchedCompanies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "SearchSettings",
                columns: new[] { "Id", "CheckEveryHours", "Exclude", "Keywords", "Locations" },
                values: new object[] { 1, 6, "", "", "" });

            migrationBuilder.CreateIndex(
                name: "IX_FoundJobs_State",
                table: "FoundJobs",
                column: "State");

            migrationBuilder.CreateIndex(
                name: "IX_FoundJobs_WatchedCompanyId_ExternalId",
                table: "FoundJobs",
                columns: new[] { "WatchedCompanyId", "ExternalId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WatchedCompanies_Board_Slug",
                table: "WatchedCompanies",
                columns: new[] { "Board", "Slug" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FoundJobs");

            migrationBuilder.DropTable(
                name: "SearchSettings");

            migrationBuilder.DropTable(
                name: "WatchedCompanies");
        }
    }
}
