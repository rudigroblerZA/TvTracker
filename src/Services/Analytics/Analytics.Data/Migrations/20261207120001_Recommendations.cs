using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Analytics.Data.Migrations
{
    /// <inheritdoc />
    public partial class Recommendations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<List<string>>(
                name: "CastNames",
                table: "shows",
                type: "text[]",
                nullable: false,
                // Shows stored before this have none until the catalog sends them again.
                defaultValueSql: "'{}'");

            migrationBuilder.AddColumn<bool>(
                name: "FeaturesKnown",
                table: "shows",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<List<string>>(
                name: "Keywords",
                table: "shows",
                type: "text[]",
                nullable: false,
                // Shows stored before this have none until the catalog sends them again.
                defaultValueSql: "'{}'");

            migrationBuilder.AddColumn<List<Guid>>(
                name: "SimilarShowIds",
                table: "shows",
                type: "uuid[]",
                nullable: false,
                // Shows stored before this have none until the catalog sends them again.
                defaultValueSql: "'{}'");

            migrationBuilder.CreateTable(
                name: "recommendation_dismissals",
                columns: table => new
                {
                    UserId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ShowId = table.Column<Guid>(type: "uuid", nullable: false),
                    DismissedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_recommendation_dismissals", x => new { x.UserId, x.ShowId });
                });

            migrationBuilder.CreateTable(
                name: "recommendations_due",
                columns: table => new
                {
                    UserId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    MarkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_recommendations_due", x => x.UserId);
                });

            migrationBuilder.CreateTable(
                name: "show_dna",
                columns: table => new
                {
                    ShowId = table.Column<Guid>(type: "uuid", nullable: false),
                    Traits = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_show_dna", x => x.ShowId);
                });

            migrationBuilder.CreateTable(
                name: "show_nanogenres",
                columns: table => new
                {
                    ShowId = table.Column<Guid>(type: "uuid", nullable: false),
                    Names = table.Column<List<string>>(type: "text[]", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_show_nanogenres", x => x.ShowId);
                });

            migrationBuilder.CreateTable(
                name: "user_recommendations",
                columns: table => new
                {
                    UserId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ShowId = table.Column<Guid>(type: "uuid", nullable: false),
                    Rank = table.Column<int>(type: "integer", nullable: false),
                    Score = table.Column<double>(type: "double precision", nullable: false),
                    Reason = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    ComputedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_user_recommendations", x => new { x.UserId, x.ShowId });
                });

            migrationBuilder.CreateIndex(
                name: "IX_user_recommendations_UserId_Rank",
                table: "user_recommendations",
                columns: new[] { "UserId", "Rank" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "recommendation_dismissals");

            migrationBuilder.DropTable(
                name: "recommendations_due");

            migrationBuilder.DropTable(
                name: "show_dna");

            migrationBuilder.DropTable(
                name: "show_nanogenres");

            migrationBuilder.DropTable(
                name: "user_recommendations");

            migrationBuilder.DropColumn(
                name: "CastNames",
                table: "shows");

            migrationBuilder.DropColumn(
                name: "FeaturesKnown",
                table: "shows");

            migrationBuilder.DropColumn(
                name: "Keywords",
                table: "shows");

            migrationBuilder.DropColumn(
                name: "SimilarShowIds",
                table: "shows");
        }
    }
}
