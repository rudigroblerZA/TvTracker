using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Analytics.API.Apis;
using Microsoft.EntityFrameworkCore;

namespace Analytics.IntegrationTests;

/// <summary>
/// Call It over HTTP: a member's call on a show's next season is stored as theirs, read back as theirs and exported;
/// what the crowd called shows once enough have. Each test's callers are its own, on the shows of
/// <see cref="AnalyticsWorld"/>: Orchard's season 2 has a date, Harbour's doesn't yet, Ledger has ended.
/// </summary>
public sealed class CallItApiTests(AnalyticsWorld world) : IClassFixture<AnalyticsWorld>
{
    private readonly AnalyticsApp app = world.App;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string CallOf(Guid showId) => $"/api/v1/shows/{showId}/call";

    private async Task<ShowCallDto> CallAsync(string userId, Guid showId, double rating)
    {
        using var response = await app.ClientFor(userId).PutAsJsonAsync(CallOf(showId), new SetCallRequest(rating), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ShowCallDto>(Ct))!;
    }

    [Fact]
    public async Task A_call_is_on_the_season_after_the_latest_aired_and_is_kept_to_one_decimal()
    {
        var userId = AnalyticsWorld.NewMember();

        var called = await CallAsync(userId, AnalyticsWorld.Orchard, 8.26);
        var read = await AnalyticsApp.GetAsync<ShowCallDto>(app.ClientFor(userId), CallOf(AnalyticsWorld.Orchard));

        Assert.Equal((2, AnalyticsWorld.OrchardSeasonTwo, 8.3), (called.SeasonNumber, called.PremieresAtUtc, called.Mine));
        // No forecast for the show. Not the crowd: the class's other tests call this show too, in whatever order.
        Assert.Equal((null, 0), (called.Model, called.Past.Count));
        Assert.Equal((called.SeasonNumber, called.PremieresAtUtc, called.Mine), (read.SeasonNumber, read.PremieresAtUtc, read.Mine));
        await using var db = app.Context();
        var stored = await db.SeasonCalls.AsNoTracking().SingleAsync(c => c.UserId == userId, Ct);
        Assert.Equal((AnalyticsWorld.Orchard, 2, 8.3, app.Time.GetUtcNow().UtcDateTime, null),
            (stored.ShowId, stored.SeasonNumber, stored.Rating, stored.CalledAtUtc, stored.Actual));
    }

    [Fact]
    public async Task Calling_again_changes_the_call_rather_than_adding_one()
    {
        var userId = AnalyticsWorld.NewMember();
        await CallAsync(userId, AnalyticsWorld.Orchard, 6);

        var changed = await CallAsync(userId, AnalyticsWorld.Orchard, 9);

        Assert.Equal(9, changed.Mine);
        await using var db = app.Context();
        Assert.Equal([9d], await db.SeasonCalls.AsNoTracking().Where(c => c.UserId == userId).Select(c => c.Rating).ToListAsync(Ct));
    }

    [Theory]
    [InlineData(0.9)]
    [InlineData(10.1)]
    public async Task A_call_outside_one_to_ten_is_refused_and_nothing_is_stored(double rating)
    {
        var userId = AnalyticsWorld.NewMember();

        using var response = await app.ClientFor(userId).PutAsJsonAsync(CallOf(AnalyticsWorld.Orchard), new SetCallRequest(rating), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("A call is a rating from 1 to 10.", problem.RootElement.GetProperty("errors").GetProperty("rating")[0].GetString());
        await using var db = app.Context();
        Assert.False(await db.SeasonCalls.AnyAsync(c => c.UserId == userId, Ct));
    }

    [Fact]
    public async Task There_is_nothing_to_call_on_a_show_that_has_ended_or_isnt_known()
    {
        var userId = AnalyticsWorld.NewMember();
        var member = app.ClientFor(userId);

        using var ended = await member.PutAsJsonAsync(CallOf(AnalyticsWorld.Ledger), new SetCallRequest(8), Ct);
        using var unknown = await member.PutAsJsonAsync(CallOf(Guid.NewGuid()), new SetCallRequest(8), Ct);

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (ended.StatusCode, unknown.StatusCode));
        Assert.Equal(HttpStatusCode.NotFound, await AnalyticsApp.StatusAsync(member, CallOf(AnalyticsWorld.Ledger)));
        Assert.Equal(HttpStatusCode.NotFound, await AnalyticsApp.StatusAsync(member, CallOf(Guid.NewGuid())));
        await using var db = app.Context();
        Assert.False(await db.SeasonCalls.AnyAsync(c => c.UserId == userId, Ct));
    }

    [Fact]
    public async Task One_members_call_isnt_anothers()
    {
        var caller = AnalyticsWorld.NewMember();
        var other = app.ClientFor(AnalyticsWorld.NewMember());
        await CallAsync(caller, AnalyticsWorld.Orchard, 7);

        var theirShow = await AnalyticsApp.GetAsync<ShowCallDto>(other, CallOf(AnalyticsWorld.Orchard));
        var theirCalls = await AnalyticsApp.GetAsync<MyCallsDto>(other, "/api/v1/me/calls");
        var theirExport = await AnalyticsApp.GetAsync<AnalyticsExportDto>(other, "/api/v1/me/export");

        // The season is open to them too; the call on it isn't theirs.
        Assert.Equal((2, null), (theirShow.SeasonNumber, theirShow.Mine));
        Assert.Empty(theirCalls.Calls);
        Assert.Empty(theirExport.SeasonCalls);
    }

    [Fact]
    public async Task Taking_a_call_back_removes_the_members_own_and_leaves_others()
    {
        var leaver = AnalyticsWorld.NewMember();
        var stayer = AnalyticsWorld.NewMember();
        await CallAsync(leaver, AnalyticsWorld.Orchard, 5);
        await CallAsync(stayer, AnalyticsWorld.Orchard, 6);

        using var deleted = await app.ClientFor(leaver).DeleteAsync(CallOf(AnalyticsWorld.Orchard), Ct);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await using var db = app.Context();
        Assert.Equal([stayer], await db.SeasonCalls.AsNoTracking().Where(c => c.UserId == leaver || c.UserId == stayer).Select(c => c.UserId).ToListAsync(Ct));
    }

    [Fact]
    public async Task What_the_crowd_called_shows_once_five_members_have()
    {
        var callers = Enumerable.Range(0, 5).Select(_ => AnalyticsWorld.NewMember()).ToList();
        ShowCallDto? fourth = null;
        ShowCallDto? fifth = null;
        for (var i = 0; i < callers.Count; i++)
        {
            var called = await CallAsync(callers[i], AnalyticsWorld.Harbour, 6 + i);
            (fourth, fifth) = i == 3 ? (called, null) : (fourth, called);
        }

        Assert.Null(fourth!.Crowd);
        // 6, 7, 8, 9 and 10. Harbour's season 2 has no date yet.
        Assert.Equal((new CrowdCallDto(8, 5), 2, null), (fifth!.Crowd, fifth.SeasonNumber, fifth.PremieresAtUtc));
    }

    [Fact]
    public async Task My_calls_lists_the_members_calls_and_suggests_the_running_shows_they_follow()
    {
        var hers = await AnalyticsApp.GetAsync<MyCallsDto>(app.ClientFor(AnalyticsWorld.Ana), "/api/v1/me/calls");

        var userId = AnalyticsWorld.NewMember();
        await CallAsync(userId, AnalyticsWorld.Orchard, 7.5);
        var mine = await AnalyticsApp.GetAsync<MyCallsDto>(app.ClientFor(userId), "/api/v1/me/calls");

        // She follows three shows and has called none: the dated premiere first, and not Quarry, which has ended.
        Assert.Empty(hers.Calls);
        Assert.Equal([(AnalyticsWorld.Orchard, 2, "open", AnalyticsWorld.OrchardSeasonTwo), (AnalyticsWorld.Harbour, 2, "open", null)],
            hers.Suggestions.Select(s => (s.ShowId, s.SeasonNumber, s.State, s.PremieresAtUtc)));
        var call = Assert.Single(mine.Calls);
        Assert.Equal((AnalyticsWorld.Orchard, "Orchard", 2, 7.5, "open", null), (call.ShowId, call.Title, call.SeasonNumber, call.Rating, call.State, call.BeatModel));
        Assert.Equal(new CallRecordDto(0, null, null, 0, 0), mine.Record);
        Assert.Empty(mine.Suggestions);
    }

    [Fact]
    public async Task The_export_holds_the_members_own_calls_and_services()
    {
        var userId = AnalyticsWorld.NewMember();
        await CallAsync(userId, AnalyticsWorld.Orchard, 4);

        var mine = await AnalyticsApp.GetAsync<AnalyticsExportDto>(app.ClientFor(userId), "/api/v1/me/export");
        var hers = await AnalyticsApp.GetAsync<AnalyticsExportDto>(app.ClientFor(AnalyticsWorld.Ana), "/api/v1/me/export");

        Assert.Equal([new ExportedCallDto(AnalyticsWorld.Orchard, 2, 4, app.Time.GetUtcNow().UtcDateTime, null)], mine.SeasonCalls);
        Assert.Empty(mine.Services);
        Assert.Equal([new ExportedServiceDto("netflix", AnalyticsWorld.Utc(2026, 5, 1).UtcDateTime)], hers.Services);
        Assert.Empty(hers.SeasonCalls);
    }
}
