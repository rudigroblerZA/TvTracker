using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Financials.Data.Migrations
{
    /// <inheritdoc />
    public partial class MemberRecords : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "erased_members",
                columns: table => new
                {
                    Key = table.Column<Guid>(type: "uuid", nullable: false),
                    ErasedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_erased_members", x => x.Key);
                });

            // The records were inbox rows until now; carry them across so a deleted member stays deleted.
            migrationBuilder.Sql("""
                INSERT INTO erased_members ("Key", "ErasedAtUtc")
                SELECT "EventId", "ProcessedAtUtc" FROM processed_integration_events WHERE "Handler" = 'erased-member'
                ON CONFLICT DO NOTHING;
                DELETE FROM processed_integration_events WHERE "Handler" = 'erased-member';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Back where the build before this one looks for them.
            migrationBuilder.Sql("""
                INSERT INTO processed_integration_events ("EventId", "Handler", "ProcessedAtUtc")
                SELECT "Key", 'erased-member', "ErasedAtUtc" FROM erased_members ON CONFLICT DO NOTHING;
                """);

            migrationBuilder.DropTable(
                name: "erased_members");
        }
    }
}
