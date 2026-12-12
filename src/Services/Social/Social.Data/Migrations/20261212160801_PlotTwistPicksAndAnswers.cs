using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Social.Data.Migrations
{
    /// <inheritdoc />
    public partial class PlotTwistPicksAndAnswers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Answer",
                table: "prediction_questions",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ProposedAtUtc",
                table: "prediction_questions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SettledAtUtc",
                table: "prediction_questions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "prediction_answer_votes",
                columns: table => new
                {
                    QuestionId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    LeagueId = table.Column<Guid>(type: "uuid", nullable: false),
                    Value = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    VotedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_prediction_answer_votes", x => new { x.QuestionId, x.UserId });
                });

            migrationBuilder.CreateTable(
                name: "prediction_players",
                columns: table => new
                {
                    LeagueId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    JoinedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_prediction_players", x => new { x.LeagueId, x.UserId });
                });

            migrationBuilder.CreateTable(
                name: "predictions",
                columns: table => new
                {
                    QuestionId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    LeagueId = table.Column<Guid>(type: "uuid", nullable: false),
                    Value = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    MadeAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_predictions", x => new { x.QuestionId, x.UserId });
                });

            migrationBuilder.CreateIndex(
                name: "IX_prediction_questions_ProposedAtUtc",
                table: "prediction_questions",
                column: "ProposedAtUtc",
                filter: "\"SettledAtUtc\" IS NULL AND \"ProposedAtUtc\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_prediction_answer_votes_LeagueId",
                table: "prediction_answer_votes",
                column: "LeagueId");

            migrationBuilder.CreateIndex(
                name: "IX_prediction_answer_votes_UserId",
                table: "prediction_answer_votes",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_prediction_players_UserId",
                table: "prediction_players",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_predictions_LeagueId",
                table: "predictions",
                column: "LeagueId");

            migrationBuilder.CreateIndex(
                name: "IX_predictions_UserId",
                table: "predictions",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "prediction_answer_votes");

            migrationBuilder.DropTable(
                name: "prediction_players");

            migrationBuilder.DropTable(
                name: "predictions");

            migrationBuilder.DropIndex(
                name: "IX_prediction_questions_ProposedAtUtc",
                table: "prediction_questions");

            migrationBuilder.DropColumn(
                name: "Answer",
                table: "prediction_questions");

            migrationBuilder.DropColumn(
                name: "ProposedAtUtc",
                table: "prediction_questions");

            migrationBuilder.DropColumn(
                name: "SettledAtUtc",
                table: "prediction_questions");
        }
    }
}
