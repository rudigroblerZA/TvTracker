using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Social.Data.Migrations
{
    /// <inheritdoc />
    public partial class PlotTwistNews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "LocksSoonToldAtUtc",
                table: "prediction_leagues",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ResultsToldAtUtc",
                table: "prediction_leagues",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "AsOfUtc",
                table: "episodes",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.CreateIndex(
                name: "IX_prediction_leagues_EpisodeId",
                table: "prediction_leagues",
                column: "EpisodeId",
                filter: "\"LocksSoonToldAtUtc\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_prediction_leagues_EpisodeId",
                table: "prediction_leagues");

            migrationBuilder.DropColumn(
                name: "LocksSoonToldAtUtc",
                table: "prediction_leagues");

            migrationBuilder.DropColumn(
                name: "ResultsToldAtUtc",
                table: "prediction_leagues");

            migrationBuilder.DropColumn(
                name: "AsOfUtc",
                table: "episodes");
        }
    }
}
