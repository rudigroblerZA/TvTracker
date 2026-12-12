using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Social.Data.Migrations
{
    /// <inheritdoc />
    public partial class PlotTwistLeagues : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "prediction_leagues",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    GroupId = table.Column<Guid>(type: "uuid", nullable: false),
                    ShowId = table.Column<Guid>(type: "uuid", nullable: false),
                    EpisodeId = table.Column<Guid>(type: "uuid", nullable: false),
                    OpenedByUserId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_prediction_leagues", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "prediction_questions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LeagueId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    Text = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Options = table.Column<List<string>>(type: "text[]", nullable: false),
                    Points = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_prediction_questions", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_prediction_leagues_GroupId_EpisodeId",
                table: "prediction_leagues",
                columns: new[] { "GroupId", "EpisodeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_prediction_leagues_OpenedByUserId",
                table: "prediction_leagues",
                column: "OpenedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_prediction_questions_LeagueId",
                table: "prediction_questions",
                column: "LeagueId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "prediction_leagues");

            migrationBuilder.DropTable(
                name: "prediction_questions");
        }
    }
}
