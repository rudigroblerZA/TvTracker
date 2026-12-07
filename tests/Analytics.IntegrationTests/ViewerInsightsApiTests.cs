using System.Net;
using System.Text.Json;
using Analytics.API.Apis;
using Analytics.Data;
using TvTracker.IntegrationEvents;

namespace Analytics.IntegrationTests;

/// <summary>
/// The per-viewer insights over HTTP: each endpoint loads the signed-in member's own watches, follows and ratings and
/// answers with what the engine makes of them; who is let in (sign-in, plan) is the route's. The rules themselves have
/// unit tests; these go by a history small enough to work out by hand (<see cref="AnalyticsWorld"/>).
/// </summary>
public sealed class ViewerInsightsApiTests(AnalyticsWorld world) : IClassFixture<AnalyticsWorld>
{
    private static readonly DateOnly Today = new(2026, 6, 15);

    private readonly AnalyticsApp app = world.App;
    private readonly HttpClient ana = world.App.ClientFor(AnalyticsWorld.Ana);
    private readonly HttpClient ben = world.App.ClientFor(AnalyticsWorld.Ben);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Streaks_count_the_members_own_days_and_weeks_in_a_row()
    {
        var hers = await AnalyticsApp.GetAsync<StreaksDto>(ana, "/api/v1/me/streaks");
        var his = await AnalyticsApp.GetAsync<StreaksDto>(ben, "/api/v1/me/streaks");

        // Friday to today, Monday: four days, in two calendar weeks.
        Assert.Equal(new StreakDto(4, 4, Today.AddDays(-3), Today, AtRisk: false), hers.Days);
        Assert.Equal(new StreakDto(2, 2, new DateOnly(2026, 6, 8), new DateOnly(2026, 6, 21), AtRisk: false), hers.Weeks);
        Assert.Equal(0, hers.BulkLeftOut);
        // One day, two weeks ago: nothing running, and none of her days.
        Assert.Equal(new StreakDto(0, 1, new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 1), AtRisk: false), his.Days);
    }

    [Fact]
    public async Task Streaks_go_by_the_day_it_was_where_the_member_is()
    {
        // 10:00 UTC is 22:00 the same day in Auckland, and its today is already Tuesday, with nothing watched yet.
        var there = await AnalyticsApp.GetAsync<StreaksDto>(ana, "/api/v1/me/streaks?tz=Pacific/Auckland");

        Assert.Equal(new StreakDto(4, 4, Today.AddDays(-3), Today, AtRisk: true), there.Days);
    }

    [Fact]
    public async Task The_waiting_room_holds_the_running_shows_the_member_is_caught_up_on_with_their_next_episode()
    {
        var hers = await AnalyticsApp.GetAsync<WaitingRoomDto>(ana, "/api/v1/me/waiting");
        var his = await AnalyticsApp.GetAsync<WaitingRoomDto>(ben, "/api/v1/me/waiting");

        var harbour = Assert.Single(hers.Shows);
        Assert.Equal((AnalyticsWorld.Harbour, "Harbour", "Netflix", "episode", AnalyticsWorld.HarbourNext, 1),
            (harbour.ShowId, harbour.Title, harbour.Network, harbour.Kind, harbour.BackAtUtc, harbour.SeasonNumber));
        Assert.Equal(AnalyticsWorld.Utc(2026, 6, 8), harbour.LastAiredUtc);
        // A third of the way into a show that has ended.
        Assert.Empty(his.Shows);
    }

    [Fact]
    public async Task The_backlog_is_the_shows_the_member_follows_and_hasnt_started_with_how_long_each_runs()
    {
        var hers = await AnalyticsApp.GetAsync<BacklogDto>(ana, "/api/v1/me/backlog");
        var his = await AnalyticsApp.GetAsync<BacklogDto>(ben, "/api/v1/me/backlog");

        // Harbour she follows too, and has started. Orchard's season 2 hasn't aired, so it isn't in its run.
        Assert.Equal([(AnalyticsWorld.Orchard, 2, 60), (AnalyticsWorld.Quarry, 6, 180)],
            hers.Shows.OrderBy(s => s.Title, StringComparer.Ordinal).Select(s => (s.ShowId, s.Episodes, s.Minutes)));
        Assert.Equal(240, hers.Minutes);
        // The one show he follows he has started.
        Assert.Empty(his.Shows);
    }

    [Fact]
    public async Task Its_complicated_does_not_count_a_special_as_an_episode_watched()
    {
        var (follower, passerBy) = (AnalyticsWorld.NewMember(), AnalyticsWorld.NewMember());
        var show = new ShowCopy { ShowId = Guid.NewGuid(), Title = "Specials first", Status = ShowStatus.Airing, Genres = ["Drama"], Popularity = 1 };
        EpisodeCopy Episode(int season) => new()
        {
            EpisodeId = Guid.NewGuid(),
            ShowId = show.ShowId,
            SeasonNumber = season,
            EpisodeNumber = 1,
            Title = "One",
            AirsAtUtc = AnalyticsWorld.Utc(2026, 4, 1),
            RuntimeMinutes = 30
        };
        var (special, regular) = (Episode(0), Episode(1));
        var at = AnalyticsWorld.Utc(2026, 6, 10).UtcDateTime;
        await using (var db = app.Context())
        {
            db.Shows.Add(show);
            db.Episodes.AddRange(special, regular);
            db.Watches.AddRange(new[] { follower, passerBy }.Select(id => new UserEpisodeWatch
            {
                UserId = id,
                EpisodeId = special.EpisodeId,
                ShowId = show.ShowId,
                WatchedAtUtc = at,
                RecordedAtUtc = at
            }));
            db.Follows.Add(new UserFollow { UserId = follower, ShowId = show.ShowId, FollowedAtUtc = AnalyticsWorld.Utc(2026, 5, 25).UtcDateTime });
            await db.SaveChangesAsync(Ct);
        }

        var followed = await AnalyticsApp.GetAsync<RelationshipsDto>(app.ClientFor(follower), "/api/v1/me/relationships");
        var unfollowed = await AnalyticsApp.GetAsync<RelationshipsDto>(app.ClientFor(passerBy), "/api/v1/me/relationships");

        // The special is no episode: followed, the show is a soft launch with nothing watched; unfollowed, it isn't started.
        Assert.Equal(("soft-launch", 0, 1), (followed.Groups.Single().Key, followed.Groups[0].Shows.Single().Watched, followed.Groups[0].Shows[0].Aired));
        Assert.Equal((0, 0), (unfollowed.Shows, unfollowed.Groups.Count));
    }

    [Fact]
    public async Task Loved_shows_weigh_the_members_own_stars_follows_and_watches()
    {
        var hers = await AnalyticsApp.GetAsync<LovedShowsDto>(ana, "/api/v1/me/loved");

        // Five stars is the most there is; a follow without stars half that; two stars is known and not loved.
        Assert.Equal(new LovedShowDto(AnalyticsWorld.Ledger, 1), hers.Loved[0]);
        Assert.Equal(new[] { AnalyticsWorld.Harbour, AnalyticsWorld.Quarry }.Order(), hers.Loved.Skip(1).Where(l => l.Weight == 0.5).Select(l => l.ShowId).Order());
        Assert.Equal(3, hers.Loved.Count);
        Assert.Equal(new[] { AnalyticsWorld.Harbour, AnalyticsWorld.Ledger, AnalyticsWorld.Orchard, AnalyticsWorld.Quarry }.Order(), hers.Known.Order());
    }

    [Fact]
    public async Task Its_complicated_gives_each_followed_or_started_show_a_status_and_the_member_their_own()
    {
        var hers = await AnalyticsApp.GetAsync<RelationshipsDto>(ana, "/api/v1/me/relationships");
        var nobodys = await AnalyticsApp.GetAsync<RelationshipsDto>(app.ClientFor(AnalyticsWorld.NewMember()), "/api/v1/me/relationships");

        // Caught up on Harbour; Orchard and Quarry followed and not started; Ledger only rated, so it isn't one.
        Assert.Equal((true, 3), (hers.Enough, hers.Shows));
        Assert.Equal(new RelationshipStatusDto("taken", "In a relationship", "It's Harbour. The rest is history."), hers.Status);
        Assert.Equal(["committed", "soft-launch"], hers.Groups.Select(g => g.Key));
        Assert.Equal(new RelationshipShowDto(AnalyticsWorld.Harbour, "Harbour", null, "Caught up on all 4 episodes.", 4, 4), hers.Groups[0].Shows.Single());
        Assert.Equal(["Orchard", "Quarry"], hers.Groups[1].Shows.Select(s => s.Title));
        Assert.All(hers.Groups[1].Shows, s => Assert.Equal("Followed 6 weeks ago. Not one episode watched.", s.Line));
        Assert.Equal((false, 0, 0), (nobodys.Enough, nobodys.Shows, nobodys.Groups.Count));
    }

    [Fact]
    public async Task The_tv_clock_counts_the_members_year_of_watches_and_waits_for_enough_of_them()
    {
        var hers = await AnalyticsApp.GetAsync<TvClockDto>(ana, "/api/v1/me/tv-clock");

        Assert.Equal((false, Today.AddDays(-3), 4, 200, 0), (hers.Enough, hers.Since, hers.Episodes, hers.Minutes, hers.BulkLeftOut));
        Assert.Null(hers.Peak);
    }

    [Fact]
    public async Task Time_off_takes_two_to_two_hundred_hours()
    {
        using var tooFew = await ben.GetAsync("/api/v1/me/time-off?hours=1", Ct);
        using var tooMany = await ben.GetAsync("/api/v1/me/time-off?hours=201", Ct);
        var weekend = await AnalyticsApp.GetAsync<TimeOffDto>(ben, "/api/v1/me/time-off?hours=4");

        Assert.Equal(HttpStatusCode.BadRequest, tooFew.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        using var problem = JsonDocument.Parse(await tooFew.Content.ReadAsStringAsync(Ct));
        Assert.Equal("Use 2 to 200 hours.", problem.RootElement.GetProperty("errors").GetProperty("hours")[0].GetString());
        Assert.Equal(240, weekend.BudgetMinutes);
        // Ledger he has started, so it isn't offered again; nothing offered runs past the four hours.
        Assert.DoesNotContain(weekend.Fits, s => s.ShowId == AnalyticsWorld.Ledger);
        Assert.All(weekend.Fits, s => Assert.True(s.Minutes <= 240));
    }

    [Fact]
    public async Task A_member_with_no_history_sees_none_of_anyone_elses()
    {
        var nobody = app.ClientFor(AnalyticsWorld.NewMember());

        var streaks = await AnalyticsApp.GetAsync<StreaksDto>(nobody, "/api/v1/me/streaks");
        var waiting = await AnalyticsApp.GetAsync<WaitingRoomDto>(nobody, "/api/v1/me/waiting");
        var backlog = await AnalyticsApp.GetAsync<BacklogDto>(nobody, "/api/v1/me/backlog");
        var calls = await AnalyticsApp.GetAsync<MyCallsDto>(nobody, "/api/v1/me/calls");
        var export = await AnalyticsApp.GetAsync<AnalyticsExportDto>(nobody, "/api/v1/me/export");

        Assert.Equal((new StreakDto(0, 0, null, null, false), 0, 0), (streaks.Days, streaks.KeptUp.Count, streaks.Due.Count));
        Assert.Empty(waiting.Shows);
        Assert.Equal((0, 0, 0), (backlog.Shows.Count, backlog.Dropped.Count, backlog.Minutes));
        Assert.Equal((0, 0), (calls.Calls.Count, calls.Suggestions.Count));
        Assert.Equal((0, 0, 0), (export.Services.Count, export.SeasonCalls.Count, export.TasteMatches.Count));
    }

    public static TheoryData<string> EveryKindOfRoute() =>
    [
        "/api/v1/me/streaks", "/api/v1/me/waiting", "/api/v1/me/backlog", "/api/v1/me/loved", "/api/v1/me/tv-clock", "/api/v1/me/time-off", "/api/v1/me/relationships",
        "/api/v1/me/calls", "/api/v1/me/export", "/api/v1/me/taste", "/api/v1/me/year", "/api/v1/me/services", "/api/v1/me/services/report",
        "/api/v1/networks/services", "/api/v1/insights/premieres", "/api/v1/insights/top-episodes", "/api/v1/insights/discover/hidden-gems",
        $"/api/v1/shows/{AnalyticsWorld.Harbour}/insights", $"/api/v1/shows/{AnalyticsWorld.Harbour}/call", $"/api/v1/shows/{AnalyticsWorld.Harbour}/catch-up",
        "/api/v1/ops/stats"
    ];

    [Theory]
    [MemberData(nameof(EveryKindOfRoute))]
    public async Task Every_route_needs_a_sign_in(string url)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, await AnalyticsApp.StatusAsync(app.Visitor, url));
    }

    public static TheoryData<string> PaidInsights() =>
    [
        "/api/v1/me/tv-clock", "/api/v1/me/loved", "/api/v1/me/year", "/api/v1/me/taste-twins", "/api/v1/me/reunions", "/api/v1/me/tv-life?born=1990",
        "/api/v1/me/while-you-wait", "/api/v1/me/spoiler-watch", "/api/v1/me/catch-up", "/api/v1/me/refreshers", "/api/v1/me/finish-outlook",
        "/api/v1/insights/networks", "/api/v1/insights/time-machine", "/api/v1/me/services", "/api/v1/networks/services"
    ];

    [Theory]
    [MemberData(nameof(PaidInsights))]
    public async Task A_paid_insight_isnt_there_for_a_member_on_free_and_is_for_one_on_plus(string url)
    {
        // The logos' host, for the services directory.
        app.Outside = _ => new HttpResponseMessage(HttpStatusCode.NotFound);

        Assert.Equal(HttpStatusCode.NotFound, await AnalyticsApp.StatusAsync(ben, url));
        Assert.Equal(HttpStatusCode.OK, await AnalyticsApp.StatusAsync(ana, url));
    }

    public static TheoryData<string> FreeInsights() =>
    [
        "/api/v1/me/streaks", "/api/v1/me/waiting", "/api/v1/me/backlog", "/api/v1/me/calls", "/api/v1/me/time-off", "/api/v1/me/taste",
        "/api/v1/me/export", "/api/v1/insights/premieres", "/api/v1/insights/season-verdicts", "/api/v1/insights/top-episodes"
    ];

    [Theory]
    [MemberData(nameof(FreeInsights))]
    public async Task The_other_insights_are_there_on_every_plan(string url)
    {
        Assert.Equal(HttpStatusCode.OK, await AnalyticsApp.StatusAsync(ben, url));
    }

    [Fact]
    public async Task A_member_who_moves_to_plus_has_the_paid_insights_at_once()
    {
        var userId = AnalyticsWorld.NewMember();
        var member = app.ClientFor(userId);

        var before = await AnalyticsApp.StatusAsync(member, "/api/v1/me/tv-clock");
        await app.PutOnPlusAsync(userId);
        var after = await AnalyticsApp.StatusAsync(member, "/api/v1/me/tv-clock");

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.OK), (before, after));
    }

    [Fact]
    public async Task The_ops_numbers_are_for_the_services_own_callers_not_members()
    {
        Assert.Equal(HttpStatusCode.Forbidden, await AnalyticsApp.StatusAsync(ana, "/api/v1/ops/stats"));
    }
}
