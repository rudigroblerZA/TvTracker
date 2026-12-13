using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Catalog.Data.Migrations
{
    /// <inheritdoc />
    public partial class ShowTmdbRating : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "TmdbCheckedAtUtc",
                table: "shows",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TmdbId",
                table: "shows",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "TmdbRating",
                table: "shows",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TmdbVotes",
                table: "shows",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TmdbCheckedAtUtc",
                table: "shows");

            migrationBuilder.DropColumn(
                name: "TmdbId",
                table: "shows");

            migrationBuilder.DropColumn(
                name: "TmdbRating",
                table: "shows");

            migrationBuilder.DropColumn(
                name: "TmdbVotes",
                table: "shows");
        }
    }
}
