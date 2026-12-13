using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Social.Data.Migrations
{
    /// <inheritdoc />
    public partial class GroupMakers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "MadeIt",
                table: "group_members",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Groups made before this: whoever joined at the moment the group was made made it. A group where that
            // names more than one member, or none (they left), has no maker.
            migrationBuilder.Sql("""
                UPDATE group_members m SET "MadeIt" = true
                FROM groups g
                WHERE g."Id" = m."GroupId" AND m."JoinedAtUtc" = g."CreatedAtUtc"
                  AND (SELECT count(*) FROM group_members o WHERE o."GroupId" = g."Id" AND o."JoinedAtUtc" = g."CreatedAtUtc") = 1;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MadeIt",
                table: "group_members");
        }
    }
}
