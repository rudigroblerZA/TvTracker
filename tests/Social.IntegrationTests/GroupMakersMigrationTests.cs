using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Social.Data;
using TvTracker.Tests;

namespace Social.IntegrationTests;

/// <summary>
/// The <c>GroupMakers</c> migration on a database that already has groups: who it says made each.
/// </summary>
public sealed class GroupMakersMigrationTests(PostgresServer server)
{
    [Fact]
    public async Task A_group_made_before_makers_were_kept_gets_the_one_member_who_joined_as_it_was_made()
    {
        var connectionString = await server.CreateDatabaseAsync();
        await using var db = new SocialContext(new DbContextOptionsBuilder<SocialContext>().UseNpgsql(connectionString).Options);
        await db.GetService<IMigrator>().MigrateAsync("PlotTwistNews", Ct);

        var made = new DateTime(2026, 3, 1, 9, 30, 15, 123, DateTimeKind.Utc).AddTicks(4560);
        Guid joined = Guid.NewGuid(), makerLeft = Guid.NewGuid(), two = Guid.NewGuid(), alone = Guid.NewGuid();
        async Task GroupAsync(Guid id, params (string User, DateTime Joined)[] members)
        {
            await db.Database.ExecuteSqlAsync($"""INSERT INTO groups ("Id", "Name", "CreatedAtUtc") VALUES ({id}, 'Housemates', {made})""", Ct);
            foreach (var (user, at) in members)
            {
                await db.Database.ExecuteSqlAsync($"""INSERT INTO group_members ("GroupId", "UserId", "JoinedAtUtc") VALUES ({id}, {user}, {at})""", Ct);
            }
        }
        await GroupAsync(joined, ("ada", made), ("bob", made.AddMinutes(5)), ("cy", made.AddDays(2)));
        await GroupAsync(makerLeft, ("bob", made.AddMinutes(5)), ("cy", made.AddDays(2)));
        // Nothing says which of two who joined at the very moment made it.
        await GroupAsync(two, ("ada", made), ("bob", made));
        await GroupAsync(alone, ("ada", made));

        await db.Database.MigrateAsync(Ct);

        var makers = (await db.GroupMembers.AsNoTracking().Where(m => m.MadeIt).ToListAsync(Ct)).Select(m => (m.GroupId, m.UserId)).Order().ToList();
        Assert.Equal(new[] { (joined, "ada"), (alone, "ada") }.Order(), makers);
        Assert.Equal(8, await db.GroupMembers.CountAsync(Ct));
    }
}
