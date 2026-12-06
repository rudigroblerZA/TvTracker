using System.Net;
using System.Net.Http.Json;
using Tracking.API.Apis;
using TvTracker;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;
using static Tracking.IntegrationTests.TrackedShows;

namespace Tracking.IntegrationTests;

/// <summary>
/// A member's lists of shows, asked over HTTP (<see cref="TrackingApp"/>): making and changing them, sharing one with
/// followers (which the other services are told), and the link anyone can open. Each test is a member of its own.
/// </summary>
public sealed class ListsApiTests(TrackingApp app) : IClassFixture<TrackingApp>, IAsyncLifetime
{
    private readonly string userId = $"member-{Guid.NewGuid():N}";
    private HttpClient member = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await SeedAsync(app);
        member = app.ClientFor(userId);
    }

    public ValueTask DisposeAsync()
    {
        member.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_new_list_is_empty_private_and_named_as_given_without_the_spaces_around()
    {
        // The clock is the class's, and another test moves it on.
        var now = app.Time.GetUtcNow().UtcDateTime;
        using var created = await member.PostAsJsonAsync("/api/v1/lists", new { name = "  Rainy days  ", description = " For when it pours " }, Ct);
        var list = await created.Content.ReadFromJsonAsync<ListSummaryDto>(Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal($"/api/v1/lists/{list!.Id}", created.Headers.Location?.ToString());
        Assert.Equal(("Rainy days", "For when it pours", 0, false, now), (list.Name, list.Description, list.ItemCount, list.Shared, list.UpdatedAtUtc));
    }

    [Fact]
    public async Task Lists_come_back_by_name_with_how_many_shows_each_holds()
    {
        var weekend = await CreateAsync("Weekend");
        await CreateAsync("Comfort");
        await AddAsync(weekend, Harbour);
        await AddAsync(weekend, Bakery);

        var lists = await TrackingApp.GetAsync<List<ListSummaryDto>>(member, "/api/v1/lists");

        Assert.Equal([("Comfort", 0), ("Weekend", 2)], lists.Select(l => (l.Name, l.ItemCount)));
    }

    [Fact]
    public async Task A_list_without_a_name_or_with_too_long_a_name_or_description_is_refused()
    {
        using var blank = await member.PostAsJsonAsync("/api/v1/lists", new { name = "   " }, Ct);
        using var longName = await member.PostAsJsonAsync("/api/v1/lists", new { name = new string('x', 101) }, Ct);
        using var longDescription = await member.PostAsJsonAsync("/api/v1/lists", new { name = "Fine", description = new string('x', 1001) }, Ct);
        var id = await CreateAsync("Fine");
        using var renamedBlank = await member.PutAsJsonAsync($"/api/v1/lists/{id}", new { name = "" }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, longName.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, longDescription.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, renamedBlank.StatusCode);
        Assert.Equal("Fine", Assert.Single(await TrackingApp.GetAsync<List<ListSummaryDto>>(member, "/api/v1/lists")).Name);
    }

    [Fact]
    public async Task A_list_shows_its_shows_in_the_order_added_and_a_show_only_once()
    {
        var id = await CreateAsync("Weekend");
        var unknown = Guid.NewGuid();
        await AddAsync(id, Bakery);
        await AddAsync(id, Harbour);
        await AddAsync(id, Bakery);
        await AddAsync(id, unknown);

        var list = await TrackingApp.GetAsync<ListDetailDto>(member, $"/api/v1/lists/{id}");

        // A show the copy of the catalog doesn't have yet is kept, without a title.
        Assert.Equal([(Bakery, "Night Bakery", 0), (Harbour, "Harbour Lights", 1), (unknown, null, 2)], list.Items.Select(i => (i.ShowId, i.Title, i.Position)));
        Assert.Equal("https://img.test/harbour.jpg", list.Items[1].PosterUrl);
    }

    [Fact]
    public async Task Taking_a_show_off_a_list_works_once()
    {
        var id = await CreateAsync("Weekend");
        await AddAsync(id, Harbour);

        using var removed = await member.DeleteAsync($"/api/v1/lists/{id}/items/{Harbour}", Ct);
        using var again = await member.DeleteAsync($"/api/v1/lists/{id}/items/{Harbour}", Ct);

        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Empty((await TrackingApp.GetAsync<ListDetailDto>(member, $"/api/v1/lists/{id}")).Items);
    }

    [Fact]
    public async Task A_list_is_its_members_alone()
    {
        var id = await CreateAsync("Private");
        await AddAsync(id, Harbour);
        using var other = app.ClientFor($"other-{Guid.NewGuid():N}");

        using var read = await other.GetAsync($"/api/v1/lists/{id}", Ct);
        using var rename = await other.PutAsJsonAsync($"/api/v1/lists/{id}", new { name = "Mine now" }, Ct);
        using var add = await other.PostAsJsonAsync($"/api/v1/lists/{id}/items", new { showId = Bakery }, Ct);
        using var remove = await other.DeleteAsync($"/api/v1/lists/{id}/items/{Harbour}", Ct);
        using var link = await other.PostAsync($"/api/v1/lists/{id}/link", null, Ct);
        using var delete = await other.DeleteAsync($"/api/v1/lists/{id}", Ct);

        Assert.All(new[] { read, rename, add, remove, link, delete }, response => Assert.Equal(HttpStatusCode.NotFound, response.StatusCode));
        Assert.Empty(await TrackingApp.GetAsync<List<ListSummaryDto>>(other, "/api/v1/lists"));
        var mine = await TrackingApp.GetAsync<ListDetailDto>(member, $"/api/v1/lists/{id}");
        Assert.Equal(("Private", 1, null), (mine.Name, mine.Items.Count, mine.LinkToken));
    }

    [Fact]
    public async Task Deleting_a_list_takes_it_away()
    {
        var id = await CreateAsync("Short-lived");

        using var deleted = await member.DeleteAsync($"/api/v1/lists/{id}", Ct);
        using var again = await member.DeleteAsync($"/api/v1/lists/{id}", Ct);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Empty(Mine<ListUnsharedIntegrationEvent>());
    }

    [Fact]
    public async Task Sharing_a_list_tells_the_other_services_what_is_on_it_and_again_when_it_changes()
    {
        var id = await CreateAsync("Weekend");
        await AddAsync(id, Harbour);
        Assert.Empty(Mine<ListSharedIntegrationEvent>());

        using var shared = await member.PutAsJsonAsync($"/api/v1/lists/{id}", new { name = "Weekend", description = "Two days", shared = true }, Ct);
        app.Time.Advance(TimeSpan.FromMinutes(5));
        await AddAsync(id, Bakery);

        Assert.Equal(HttpStatusCode.NoContent, shared.StatusCode);
        var told = Mine<ListSharedIntegrationEvent>().ToList();
        Assert.Equal(2, told.Count);
        Assert.Equal((id, "Weekend", "Two days"), (told[0].ListId, told[0].Name, told[0].Description));
        Assert.Equal([Harbour], told[0].ShowIds);
        Assert.Equal([Harbour, Bakery], told[1].ShowIds);
        Assert.True(told[1].UpdatedAtUtc > told[0].UpdatedAtUtc);
        Assert.True((await TrackingApp.GetAsync<ListDetailDto>(member, $"/api/v1/lists/{id}")).Shared);
    }

    [Fact]
    public async Task A_rename_that_doesnt_mention_sharing_leaves_it_as_it_was()
    {
        var id = await CreateAsync("Weekend");
        using var shared = await member.PutAsJsonAsync($"/api/v1/lists/{id}", new { name = "Weekend", shared = true }, Ct);

        using var renamed = await member.PutAsJsonAsync($"/api/v1/lists/{id}", new { name = "Long weekend" }, Ct);

        var list = await TrackingApp.GetAsync<ListDetailDto>(member, $"/api/v1/lists/{id}");
        Assert.Equal(("Long weekend", true), (list.Name, list.Shared));
        Assert.Equal("Long weekend", Mine<ListSharedIntegrationEvent>().Last().Name);
        Assert.Empty(Mine<ListUnsharedIntegrationEvent>());
    }

    [Fact]
    public async Task Making_a_shared_list_private_or_deleting_it_says_it_is_no_longer_shared()
    {
        var madePrivate = await CreateAsync("One");
        var deleted = await CreateAsync("Two");
        foreach (var id in new[] { madePrivate, deleted })
        {
            using var shared = await member.PutAsJsonAsync($"/api/v1/lists/{id}", new { name = "Shared", shared = true }, Ct);
        }

        using var unshare = await member.PutAsJsonAsync($"/api/v1/lists/{madePrivate}", new { name = "Shared", shared = false }, Ct);
        using var delete = await member.DeleteAsync($"/api/v1/lists/{deleted}", Ct);

        Assert.Equal([madePrivate, deleted], Mine<ListUnsharedIntegrationEvent>().Select(e => e.ListId));
    }

    [Fact]
    public async Task A_lists_link_stays_the_same_until_it_is_taken_away_and_anyone_with_it_can_read_the_list()
    {
        var id = await CreateAsync("Weekend", "Two days");
        await AddAsync(id, Harbour);

        var token = await LinkAsync(id);
        var sameToken = await LinkAsync(id);
        var linked = await TrackingApp.GetAsync<LinkedListDto>(app.Visitor, $"/api/v1/linked-lists/{token}");

        Assert.Equal(token, sameToken);
        Assert.Equal(token, (await TrackingApp.GetAsync<ListDetailDto>(member, $"/api/v1/lists/{id}")).LinkToken);
        Assert.Equal(("Weekend", "Two days"), (linked.Name, linked.Description));
        Assert.Equal(new LinkedListItemDto(Harbour, "Harbour Lights", "https://img.test/harbour.jpg"), Assert.Single(linked.Items));
    }

    [Fact]
    public async Task A_link_taken_away_stops_working_and_a_new_one_is_different()
    {
        var id = await CreateAsync("Weekend");
        var token = await LinkAsync(id);

        using var removed = await member.DeleteAsync($"/api/v1/lists/{id}/link", Ct);
        using var old = await app.Visitor.GetAsync($"/api/v1/linked-lists/{token}", Ct);
        var next = await LinkAsync(id);

        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, old.StatusCode);
        Assert.NotEqual(token, next);
    }

    [Fact]
    public async Task A_link_no_list_has_is_not_found()
    {
        using var unknown = await app.Visitor.GetAsync("/api/v1/linked-lists/not-a-real-token", Ct);
        using var tooLong = await app.Visitor.GetAsync($"/api/v1/linked-lists/{new string('a', 33)}", Ct);

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, tooLong.StatusCode);
    }

    [Fact]
    public async Task The_limits_name_the_members_plan_from_the_services_own_copy_and_count_their_lists()
    {
        await CreateAsync("One");
        await CreateAsync("Two");
        var free = await TrackingApp.GetAsync<ListLimitsDto>(member, "/api/v1/lists/limits");

        await using (var db = app.Context())
        {
            db.Plans.Add(new UserPlanCopy { UserId = userId, Plan = Plans.Plus, ChangedAtUtc = TrackingApp.Now });
            await db.SaveChangesAsync(Ct);
        }
        var plus = await TrackingApp.GetAsync<ListLimitsDto>(member, "/api/v1/lists/limits");

        // Neither plan caps lists or keeps them private today; the plan read is what a limit would go by.
        Assert.Equal(new ListLimitsDto(Plans.Free, null, true, 2, true), free);
        Assert.Equal(new ListLimitsDto(Plans.Plus, null, true, 2, true), plus);
    }

    private IEnumerable<T> Mine<T>() where T : TvTracker.EventBus.IntegrationEvent, TvTracker.EventBus.IAboutMember => app.Bus.Of<T>().Where(e => e.UserId == userId);

    private async Task<Guid> CreateAsync(string name, string? description = null)
    {
        using var response = await member.PostAsJsonAsync("/api/v1/lists", new { name, description }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ListSummaryDto>(Ct))!.Id;
    }

    private async Task AddAsync(Guid listId, Guid showId)
    {
        using var response = await member.PostAsJsonAsync($"/api/v1/lists/{listId}/items", new { showId }, Ct);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private async Task<string> LinkAsync(Guid listId)
    {
        using var response = await member.PostAsync($"/api/v1/lists/{listId}/link", null, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ListLinkDto>(Ct))!.Token;
    }
}
