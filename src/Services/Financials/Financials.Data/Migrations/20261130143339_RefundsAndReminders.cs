using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Financials.Data.Migrations
{
    /// <inheritdoc />
    public partial class RefundsAndReminders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "PaymentFailedAtUtc",
                table: "subscriptions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RenewalRemindedForUtc",
                table: "subscriptions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "RefundedAmount",
                table: "payment_receipts",
                type: "numeric",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<DateTime>(
                name: "RefundedAtUtc",
                table: "payment_receipts",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PaymentFailedAtUtc",
                table: "subscriptions");

            migrationBuilder.DropColumn(
                name: "RenewalRemindedForUtc",
                table: "subscriptions");

            migrationBuilder.DropColumn(
                name: "RefundedAmount",
                table: "payment_receipts");

            migrationBuilder.DropColumn(
                name: "RefundedAtUtc",
                table: "payment_receipts");
        }
    }
}
