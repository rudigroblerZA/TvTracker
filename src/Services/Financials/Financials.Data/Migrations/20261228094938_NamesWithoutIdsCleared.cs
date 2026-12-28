using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Financials.Data.Migrations
{
    /// <inheritdoc />
    public partial class NamesWithoutIdsCleared : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Settings saved before the admin's id was kept beside their name can't be found when that admin deletes
            // their account, so the name comes off. Only "last saved by" is lost.
            migrationBuilder.Sql("""update payment_settings set "UpdatedBy" = null where "UpdatedById" is null and "UpdatedBy" is not null""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The names are gone; the schema is as it was.
        }
    }
}
