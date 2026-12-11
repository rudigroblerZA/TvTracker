using Catalog.API.IntegrationEvents;
using Catalog.API.Services;
using Catalog.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;
using TvTracker.Tests;

namespace Catalog.IntegrationTests;

/// <summary>
/// A group's pick, as Catalog hears it: on the member's list as a show they plan to watch, unless they voted no,
/// follow it already, or the show is gone.
/// </summary>
public sealed class GroupPickFollowTests(CatalogDatabase database) : IClassFixture<CatalogDatabase>
{
    private readonly string member = $"pick-{Guid.NewGuid():N}";
    private readonly RecordingEventBus bus = new();

    private static GroupPickDecidedIntegrationEvent Picked(string member, Guid show, bool? votedNo = false) =>
        new(member, Guid.NewGuid(), Guid.NewGuid(), "Housemates", show, "A Show", votedNo);

    private async Task<Guid> AddShowAsync()
    {
        var id = Guid.NewGuid();
        await using var db = database.Context();
        db.Shows.Add(new Show { Id = id, Source = "test", ExternalId = id.ToString("N"), Title = "A Show" });
        await db.SaveChangesAsync(Ct);
        return id;
    }

    private async Task PickedAsync(GroupPickDecidedIntegrationEvent e)
    {
        var cache = new ServiceCollection().AddHybridCache().Services.BuildServiceProvider().GetRequiredService<HybridCache>();
        await using var db = database.Context();
        var outbox = new IntegrationEventOutbox<CatalogContext>(db, bus, TimeProvider.System, NullLogger<IntegrationEventOutbox<CatalogContext>>.Instance);
        await new GroupPickFollowHandler(db, outbox, new UserCache(cache)).HandleAsync(e, Ct);
    }

    private async Task<List<(WatchStatus Status, DateTime At)>> FollowsAsync(Guid show)
    {
        await using var db = database.Context();
        return [.. (await db.Follows.AsNoTracking().Where(f => f.UserId == member && f.ShowId == show).ToListAsync(Ct)).Select(f => (f.Status, f.FollowedAtUtc))];
    }

    [Fact]
    public async Task A_pick_goes_on_the_members_list_once_as_one_they_plan_to_watch_and_is_announced()
    {
        var show = await AddShowAsync();
        var picked = Picked(member, show);

        await PickedAsync(picked);
        await PickedAsync(picked);

        var follow = Assert.Single(await FollowsAsync(show));
        Assert.Equal(WatchStatus.PlanToWatch, follow.Status);
        Assert.Equal(picked.CreatedAt.UtcDateTime, follow.At, TimeSpan.FromMilliseconds(1));
        // Sent straight after the save, as a follow made by hand is, and once.
        var sent = Assert.Single(bus.Published.OfType<ShowFollowedIntegrationEvent>());
        Assert.Equal((member, show), (sent.UserId, sent.ShowId));
    }

    [Theory]
    [InlineData(true)]
    // An event from before picks were put on lists doesn't say how the member voted.
    [InlineData(null)]
    public async Task A_pick_is_not_put_on_the_list_of_a_member_who_voted_no_or_whose_vote_is_not_known(bool? votedNo)
    {
        var show = await AddShowAsync();

        await PickedAsync(Picked(member, show, votedNo));

        Assert.Empty(await FollowsAsync(show));
    }

    [Fact]
    public async Task A_pick_the_member_already_follows_keeps_their_status()
    {
        var show = await AddShowAsync();
        var since = new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc);
        await using (var db = database.Context())
        {
            db.Follows.Add(new Follow { UserId = member, ShowId = show, Status = WatchStatus.Watching, FollowedAtUtc = since, UpdatedAtUtc = since });
            await db.SaveChangesAsync(Ct);
        }

        await PickedAsync(Picked(member, show));

        Assert.Equal([(WatchStatus.Watching, since)], await FollowsAsync(show));
    }

    [Fact]
    public async Task A_pick_of_a_show_the_catalog_no_longer_has_adds_nothing()
    {
        var gone = Guid.NewGuid();

        await PickedAsync(Picked(member, gone));

        Assert.Empty(await FollowsAsync(gone));
    }
}
