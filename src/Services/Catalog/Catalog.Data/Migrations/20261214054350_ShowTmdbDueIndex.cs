using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Catalog.Data.Migrations
{
    /// <inheritdoc />
    public partial class ShowTmdbDueIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_shows_TmdbCheckedAtUtc",
                table: "shows",
                column: "TmdbCheckedAtUtc",
                filter: "\"ImdbId\" IS NOT NULL AND \"ImdbId\" <> ''");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_shows_TmdbCheckedAtUtc",
                table: "shows");
        }
    }
}
