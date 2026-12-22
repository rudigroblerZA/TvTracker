using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Social.Data.Migrations
{
    /// <inheritdoc />
    public partial class AlertIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_user_shows_ShowId_UserId",
                table: "user_shows",
                columns: new[] { "ShowId", "UserId" },
                filter: "\"Followed\"");

            migrationBuilder.CreateIndex(
                name: "IX_notification_show_preferences_ShowId_UserId",
                table: "notification_show_preferences",
                columns: new[] { "ShowId", "UserId" },
                filter: "\"Muted\"");

            migrationBuilder.CreateIndex(
                name: "IX_notification_deliveries_UserId",
                table: "notification_deliveries",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_user_shows_ShowId_UserId",
                table: "user_shows");

            migrationBuilder.DropIndex(
                name: "IX_notification_show_preferences_ShowId_UserId",
                table: "notification_show_preferences");

            migrationBuilder.DropIndex(
                name: "IX_notification_deliveries_UserId",
                table: "notification_deliveries");
        }
    }
}
