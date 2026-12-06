using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Financials.Data.Migrations
{
    /// <inheritdoc />
    public partial class RenewalReminders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ContinuingRemindedAtUtc",
                table: "subscriptions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "EarlyRenewalRemindedForUtc",
                table: "subscriptions",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ContinuingRemindedAtUtc",
                table: "subscriptions");

            migrationBuilder.DropColumn(
                name: "EarlyRenewalRemindedForUtc",
                table: "subscriptions");
        }
    }
}
