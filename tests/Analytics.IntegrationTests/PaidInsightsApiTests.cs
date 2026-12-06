using System.Net;
using Analytics.Data;
using TvTracker;
using TvTracker.IntegrationEvents;

namespace Analytics.IntegrationTests;

/// <summary>
/// The paid per-viewer insights over HTTP, by <see cref="AnalyticsWorld"/>'s two members, both on Plus here: what each
/// endpoint loads of the member's own history and what the engine makes of it, small enough to work out by hand.
/// </summary>
public sealed class PaidInsightsApiTests(AnalyticsWorld world) : IClassFixture<AnalyticsWorld>, IAsyncLifetime
{
    private static readonly DateOnly Today = new(2026, 6, 15);

    private readonly HttpClient ana = world.App.ClientFor(AnalyticsWorld.Ana);
    private readonly HttpClient ben = world.App.ClientFor(AnalyticsWorld.Ben);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await using var db = world.App.Context();
        if (!db.Plans.Any(p => p.UserId == AnalyticsWorld.Ben))
        {
            await world.App.PutOnPlusAsync(AnalyticsWorld.Ben);
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Catch_up_plans_the_episodes_before_a_followed_shows_premiere_at_the_members_own_pace()
    {
        var hers = await AnalyticsApp.GetAsync<List<CatchUpDto>>(ana, "/api/v1/me/catch-up");
        var his = await AnalyticsApp.GetAsync<List<CatchUpDto>>(ben, "/api/v1/me/catch-up");
        var hisOrchard = await AnalyticsApp.GetAsync<CatchUpDto>(ben, $"/api/v1/shows/{AnalyticsWorld.Orchard}/catch-up");
        var endedShow = await AnalyticsApp.StatusAsync(ana, $"/api/v1/shows/{AnalyticsWorld.Quarry}/catch-up");

        // Orchard's second season is 16 days off and she hasn't started: two half-hours, against her 200 minutes in 8 weeks.
        var plan = Assert.Single(hers);
        Assert.Equal((AnalyticsWorld.Orchard, new CatchUpPremiereDto(2, AnalyticsWorld.OrchardSeasonTwo), 16, 25, "full"),
            (plan.ShowId, plan.Premiere, plan.DaysLeft, plan.YourMinutesPerWeek, plan.Path));
        Assert.Equal(new CatchUpPathDto(2, 60, 0.9, 27, "tight", new DateOnly(2026, 6, 14)), plan.Full);
        Assert.Null(plan.Cut);
        Assert.Equal([(Today, 30, 1), (Today.AddDays(7), 30, 2)], plan.Weeks.Select(w => (w.Starts, w.Minutes, w.Episodes.Single().EpisodeNumber)));
        // He doesn't follow it, so it isn't on his list; asked for by name, it's planned at his slower pace.
        Assert.Empty(his);
        Assert.Equal((7, "behind"), (hisOrchard.YourMinutesPerWeek, hisOrchard.Full.Verdict));
        // Nothing of Quarry is coming.
        Assert.Equal(HttpStatusCode.NoContent, endedShow);
    }

    [Fact]
    public async Task While_you_wait_gives_each_awaited_show_the_days_and_minutes_until_it_is_back()
    {
        var hers = await AnalyticsApp.GetAsync<WhileYouWaitDto>(ana, "/api/v1/me/while-you-wait");
        var his = await AnalyticsApp.GetAsync<WhileYouWaitDto>(ben, "/api/v1/me/while-you-wait");

        Assert.Equal((25, false), (hers.YourMinutesPerWeek, hers.PaceAssumed));
        var wait = Assert.Single(hers.Waits);
        // A week at 25 minutes a week: no show she could start fits in it.
        Assert.Equal((AnalyticsWorld.Harbour, "episode", Today.AddDays(7), 1, 7, 25, 0),
            (wait.ShowId, wait.Kind, wait.BackAt, wait.SeasonNumber, wait.DaysLeft, wait.BudgetMinutes, wait.Picks.Count));
        // He's caught up on nothing that's still running.
        Assert.Empty(his.Waits);
    }

    [Fact]
    public async Task The_finish_outlook_says_when_a_show_in_progress_will_be_done_at_the_pace_it_is_being_watched()
    {
        var hers = await AnalyticsApp.GetAsync<List<FinishOutlookDto>>(ana, "/api/v1/me/finish-outlook");
        var his = await AnalyticsApp.GetAsync<List<FinishOutlookDto>>(ben, "/api/v1/me/finish-outlook");
        var hisLedger = await AnalyticsApp.GetAsync<FinishOutlookDto>(ben, $"/api/v1/shows/{AnalyticsWorld.Ledger}/finish-outlook");
        var notStarted = await AnalyticsApp.StatusAsync(ben, $"/api/v1/shows/{AnalyticsWorld.Harbour}/finish-outlook");

        // She has watched all that has aired of the one show she started.
        Assert.Empty(hers);
        var outlook = Assert.Single(his);
        Assert.Equal((AnalyticsWorld.Ledger, 1, 3, 120, "slowing", new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc)),
            (outlook.ShowId, outlook.Watched, outlook.Aired, outlook.MinutesLeft, outlook.Status, outlook.LastWatchedAtUtc));
        Assert.Equal(outlook.ShowId, hisLedger.ShowId);
        Assert.Equal(HttpStatusCode.NoContent, notStarted);
    }

    [Fact]
    public async Task Year_in_tv_adds_up_the_members_own_year()
    {
        var hers = await AnalyticsApp.GetAsync<YearInTvDto>(ana, "/api/v1/me/year");
        var his = await AnalyticsApp.GetAsync<YearInTvDto>(ben, "/api/v1/me/year?year=2026");

        Assert.Equal((2026, 4, 200, 1, 1, 4, 4), (hers.Year, hers.Episodes, hers.Minutes, hers.Shows, hers.NewShows, hers.DaysWatched, hers.LongestStreak));
        Assert.Equal([2026], hers.Years);
        Assert.Equal(new YearMonthDto(6, "June", 4, 200), hers.BusiestMonth);
        Assert.Equal([new YearShowDto(AnalyticsWorld.Harbour, "Harbour", null, 4, 200)], hers.TopShows);
        Assert.Equal([new YearShareDto("Crime", 200, 1)], hers.Genres);
        Assert.Equal(new YearShareDto("Netflix", 200, 1), hers.TopNetwork);
        // Caught up on a show that's still running isn't finishing it.
        Assert.Equal((0, AnalyticsWorld.Harbour), (hers.Finished.Count, hers.CaughtUp.Single().ShowId));
        Assert.Equal((1, 60, "HBO", 0), (his.Episodes, his.Minutes, his.TopNetwork!.Name, his.CaughtUp.Count));
    }

    [Fact]
    public async Task Tv_life_sets_the_catalogs_years_beside_the_members_age_and_what_they_watched()
    {
        var hers = await AnalyticsApp.GetAsync<TvLifeDto>(ana, "/api/v1/me/tv-life?born=1990");

        Assert.Equal(1990, hers.Born);
        Assert.Equal([(2024, 34), (2025, 35), (2026, 36)], hers.Years.Select(y => (y.Year, y.Age)));
        Assert.Equal(["Quarry"], hers.Years[0].Premieres.Select(s => s.Title));
        Assert.Equal(["Quarry"], hers.Years[0].Finales.Select(s => s.Title));
        Assert.Null(hers.Years[0].Yours);
        Assert.Equal([("Harbour", true), ("Orchard", false)], hers.Years[2].Premieres.Select(s => (s.Title, s.Watched)));
        Assert.Equal((1, 1, 200, AnalyticsWorld.Harbour), (hers.Years[2].Yours!.Started, hers.Years[2].Yours!.Finished, hers.Years[2].Yours!.Minutes, hers.Years[2].Yours!.TopShow!.ShowId));
        Assert.Equal((0, 2026, 2026), (hers.Facts.OlderThanYou, hers.Facts.OldestYear, hers.Facts.BiggestYear));
    }

    [Fact]
    public async Task Time_off_fits_whole_shows_the_member_hasnt_started_into_the_hours_they_have()
    {
        var hers = await AnalyticsApp.GetAsync<TimeOffDto>(ana, "/api/v1/me/time-off?hours=6");
        var his = await AnalyticsApp.GetAsync<TimeOffDto>(ben, "/api/v1/me/time-off?hours=6");

        Assert.Equal(360, hers.BudgetMinutes);
        // Three hours each, as good as each other (so by title), and together exactly the six she has. Orchard, which
        // she rated two stars, isn't offered.
        Assert.Equal([(AnalyticsWorld.Ledger, 3, 180), (AnalyticsWorld.Quarry, 6, 180)], hers.Fits.Select(f => (f.ShowId, f.Episodes, f.Minutes)));
        Assert.Equal(["Your kind of show: Crime"], hers.Fits[1].Reasons);
        Assert.Equal(360, hers.Mix!.Minutes);
        // He has started Ledger, so only Quarry is left of the ended shows, and one show is no mix.
        Assert.Equal([AnalyticsWorld.Quarry], his.Fits.Select(f => f.ShowId));
        Assert.Null(his.Mix);
    }

    [Fact]
    public async Task The_essential_cut_says_why_a_short_show_has_none()
    {
        var cut = await AnalyticsApp.GetAsync<EssentialCutDto>(ana, $"/api/v1/shows/{AnalyticsWorld.Quarry}/essential-cut");
        var unknown = await AnalyticsApp.StatusAsync(ana, $"/api/v1/shows/{Guid.NewGuid()}/essential-cut");

        Assert.Equal((AnalyticsWorld.Quarry, false, "It has 6 episodes; the essential cut is for shows with 20 or more."), (cut.ShowId, cut.Available, cut.Reason));
        Assert.Equal((6, 180), (cut.Full.Episodes, cut.Full.Minutes));
        Assert.Equal(HttpStatusCode.NotFound, unknown);
    }
}

/// <summary>
/// The paid insights that need more than <see cref="AnalyticsWorld"/> holds: each test adds shows, cast and a member of
/// its own on Plus, and asks only about those.
/// </summary>
public sealed class PaidInsightsWithHistoryApiTests(AnalyticsWorld world) : IClassFixture<AnalyticsWorld>
{
    private static readonly DateTimeOffset Now = AnalyticsApp.Now;

    private readonly AnalyticsApp app = world.App;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ShowCopy Show(string title, ShowStatus status = ShowStatus.Ended, double popularity = 50) =>
        new() { ShowId = Guid.NewGuid(), Title = title, Status = status, Genres = ["Drama"], Popularity = popularity };

    private static EpisodeCopy Episode(ShowCopy show, int season, int number, DateTimeOffset airs, int minutes = 30, double? rating = null) => new()
    {
        EpisodeId = Guid.NewGuid(),
        ShowId = show.ShowId,
        SeasonNumber = season,
        EpisodeNumber = number,
        Title = $"Episode {number}",
        AirsAtUtc = airs,
        RuntimeMinutes = minutes,
        ExternalRating = rating
    };

    private static UserEpisodeWatch Watch(string userId, EpisodeCopy episode, DateTimeOffset at) =>
        new() { UserId = userId, EpisodeId = episode.EpisodeId, ShowId = episode.ShowId, WatchedAtUtc = at.UtcDateTime, RecordedAtUtc = at.UtcDateTime };

    private static UserShowRating Rated(string userId, ShowCopy show, int stars) =>
        new() { UserId = userId, ShowId = show.ShowId, Stars = stars, RatedAtUtc = Now.UtcDateTime.AddDays(-30) };

    private static UserFollow Follow(string userId, ShowCopy show) =>
        new() { UserId = userId, ShowId = show.ShowId, FollowedAtUtc = Now.UtcDateTime.AddDays(-300) };

    /// <summary>
    /// A new member on Plus, with what <paramref name="seed"/> adds for them.
    /// </summary>
    private async Task<HttpClient> MemberWithAsync(Action<AnalyticsContext, string> seed)
    {
        var member = AnalyticsWorld.NewMember();
        await using var db = app.Context();
        seed(db, member);
        db.Plans.Add(new TvTracker.Persistence.UserPlanCopy { UserId = member, Plan = Plans.Plus, ChangedAtUtc = Now });
        await db.SaveChangesAsync(Ct);
        return app.ClientFor(member);
    }

    [Fact]
    public async Task Taste_twins_are_the_members_who_rate_alike_and_the_picks_what_enough_of_them_love()
    {
        var rated = Enumerable.Range(1, 5).Select(n => Show($"Rated {n}")).ToList();
        var (pick, lovedByFew, theirsOnly) = (Show("Breakwater"), Show("Tideline"), Show("Saltmarsh"));
        var member = await MemberWithAsync((db, me) =>
        {
            db.Shows.AddRange(rated);
            db.Shows.AddRange(pick, lovedByFew, theirsOnly);
            db.ShowRatings.AddRange(rated.Select((s, i) => Rated(me, s, i < 2 ? 5 : 4)));
            // Five who rate her first three shows just as she does, and all love Breakwater; four of them, Tideline.
            for (var n = 0; n < 5; n++)
            {
                var twin = $"twin-{n}-{me}";
                db.ShowRatings.AddRange(rated.Take(3).Select((s, i) => Rated(twin, s, i < 2 ? 5 : 4)));
                db.ShowRatings.Add(Rated(twin, pick, 5));
                if (n < 4)
                {
                    db.ShowRatings.Add(Rated(twin, lovedByFew, 5));
                }
            }
            // And one who shares the three shows and thinks the opposite: no twin, and what they love is no pick.
            db.ShowRatings.AddRange(rated.Take(3).Select(s => Rated($"opposite-{me}", s, 1)));
            db.ShowRatings.Add(Rated($"opposite-{me}", theirsOnly, 5));
        });
        // Four rated, and only two of them hers, so no twin of hers either.
        var tooFew = await MemberWithAsync((db, me) => db.ShowRatings.AddRange(rated.Skip(3).Append(lovedByFew).Append(theirsOnly).Select(s => Rated(me, s, 5))));
        var noTwins = await MemberWithAsync((db, me) => db.ShowRatings.AddRange(rated.Select(s => Rated(me, s, 2))));

        var hers = await AnalyticsApp.GetAsync<TasteTwinsDto>(member, "/api/v1/me/taste-twins");
        var fourRated = await AnalyticsApp.GetAsync<TasteTwinsDto>(tooFew, "/api/v1/me/taste-twins");
        var alone = await AnalyticsApp.GetAsync<TasteTwinsDto>(noTwins, "/api/v1/me/taste-twins");

        Assert.Equal((5, 5, 1.0, null), (hers.RatedShows, hers.Twins, hers.Agreement, hers.Reason));
        Assert.Equal([new TwinPickDto(pick.ShowId, "Breakwater", null, 5, 5, null)], hers.Picks);
        Assert.Equal(rated.Take(3).Select(s => s.ShowId).ToHashSet(), hers.AgreeOn.Select(s => s.ShowId).ToHashSet());
        Assert.Equal((0, "Rate 1 more show to find your taste twins."), (fourRated.Twins, fourRated.Reason));
        Assert.Equal((0, "Not enough people here share your taste yet. Rating more shows helps."), (alone.Twins, alone.Reason));
    }

    [Fact]
    public async Task The_reunion_radar_finds_where_two_of_a_loved_shows_cast_are_together_again()
    {
        var loved = Show("Harbour Lights");
        var (mara, tom, ines) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        PersonCastCreditCopy Credit(Guid person, string externalId, string title, string character, ShowStatus status = ShowStatus.Upcoming) => new()
        {
            PersonId = person,
            ShowExternalId = externalId,
            Title = title,
            Status = status,
            Premiered = new DateOnly(2019, 1, 1),
            Character = character
        };
        var member = await MemberWithAsync((db, me) =>
        {
            db.Shows.Add(loved);
            db.ShowRatings.Add(Rated(me, loved, 5));
            db.Cast.AddRange(
                new CastCopy { ShowId = loved.ShowId, PersonName = "Mara Voss", PersonId = mara, Character = "Captain Reyes", Order = 0 },
                new CastCopy { ShowId = loved.ShowId, PersonName = "Tom Hale", PersonId = tom, Character = "Eli", Order = 3 },
                new CastCopy { ShowId = loved.ShowId, PersonName = "Ines Park", PersonId = ines, Character = "June", Order = 1 });
            db.CastCredits.AddRange(
                Credit(mara, "tvmaze:900", "Breakwater", "Dr. Lin"),
                Credit(tom, "tvmaze:900", "Breakwater", "Sam"),
                // One of them alone is no reunion.
                Credit(mara, "tvmaze:901", "Solo Run", "Kit", ShowStatus.Ended));
        });

        var radar = await AnalyticsApp.GetAsync<ReunionRadarDto>(member, "/api/v1/me/reunions");

        // Ines's other work hasn't been fetched yet.
        Assert.Equal((1, 1), (radar.LovedShows, radar.ActorsPending));
        var reunion = Assert.Single(radar.Reunions);
        Assert.Equal(("tvmaze:900", "Breakwater", ShowStatus.Upcoming), (reunion.Show.ExternalId, reunion.Show.Title, reunion.Show.Status));
        Assert.Equal(new ReunionSourceDto(loved.ShowId, "Harbour Lights", null), reunion.From);
        Assert.Equal([new ReunionPersonDto(mara, "Mara Voss", "Captain Reyes", "Dr. Lin", false), new ReunionPersonDto(tom, "Tom Hale", "Eli", "Sam", false)], reunion.People);
        // Five stars; first billed counts whole and fourth billed half.
        Assert.Equal((1.5, true), (reunion.Score, reunion.IsNew));
    }

    [Fact]
    public async Task Spoiler_watch_weighs_the_recent_episodes_the_member_hasnt_seen_by_how_new_they_are()
    {
        var show = Show("Signal Fire", ShowStatus.Airing, popularity: 100);
        var episodes = new[] { -16, -9, -2, 5 }.Select((days, i) => Episode(show, 1, i + 1, Now.AddDays(days), 40)).ToList();
        var quiet = Show("Backwater", ShowStatus.Airing, popularity: 100);
        var member = await MemberWithAsync((db, me) =>
        {
            db.Shows.AddRange(show, quiet);
            db.Episodes.AddRange(episodes);
            // Followed too, but nothing of it aired in the last two weeks.
            db.Episodes.Add(Episode(quiet, 1, 1, Now.AddDays(-40)));
            db.Follows.AddRange(Follow(me, show), Follow(me, quiet));
            db.Watches.Add(Watch(me, episodes[0], Now.AddDays(-15)));
        });

        var watch = await AnalyticsApp.GetAsync<SpoilerWatchDto>(member, "/api/v1/me/spoiler-watch");

        var risk = Assert.Single(watch.Shows);
        // e^(-9/5) + e^(-2/5) = 0.17 + 0.67, for a show as popular as they come.
        Assert.Equal((show.ShowId, "medium", 0.84, 2, 2, 80, true), (risk.ShowId, risk.Level, risk.Score, risk.Unseen, risk.Behind, risk.BehindMinutes, risk.Started));
        Assert.Equal(new SpoilerEpisodeDto(1, 3, Now.AddDays(-2), "episode"), risk.Latest);
        Assert.InRange(risk.CalmsAround!.Value, Now.AddDays(3), Now.AddDays(4));
    }

    [Fact]
    public async Task A_refresher_is_due_for_a_followed_show_left_long_ago_with_more_to_watch()
    {
        var show = Show("Tidewrack", ShowStatus.Renewed);
        var episodes = Enumerable.Range(1, 6).Select(n => Episode(show, 1, n, Now.AddDays(-500 + 7 * n))).ToList();
        var returns = Episode(show, 2, 1, Now.AddDays(20));
        var recent = Show("Last Week", ShowStatus.Ended);
        var recentEpisodes = Enumerable.Range(1, 2).Select(n => Episode(recent, 1, n, Now.AddDays(-400))).ToList();
        var member = await MemberWithAsync((db, me) =>
        {
            db.Shows.AddRange(show, recent);
            db.Episodes.AddRange(episodes);
            db.Episodes.Add(returns);
            db.Episodes.AddRange(recentEpisodes);
            db.Follows.AddRange(Follow(me, show), Follow(me, recent));
            db.Watches.AddRange(episodes.Take(3).Select(e => Watch(me, e, Now.AddDays(-200))));
            // Left a week ago: nothing to be reminded of yet.
            db.Watches.Add(Watch(me, recentEpisodes[0], Now.AddDays(-7)));
        });

        var due = await AnalyticsApp.GetAsync<List<RefresherDto>>(member, "/api/v1/me/refreshers");
        var one = await AnalyticsApp.GetAsync<RefresherDto>(member, $"/api/v1/shows/{show.ShowId}/refresher?minutes=30");
        var tooShort = await AnalyticsApp.StatusAsync(member, $"/api/v1/shows/{show.ShowId}/refresher?minutes=29");

        var refresher = Assert.Single(due);
        Assert.Equal((show.ShowId, true, 200, 120), (refresher.ShowId, refresher.Due, refresher.DaysSince, refresher.BudgetMinutes));
        Assert.Equal((episodes[2].EpisodeId, "left-off"), (refresher.LeftOff.EpisodeId, refresher.LeftOff.Why));
        Assert.Equal(new RefresherAheadDto(3, 90, episodes[3].EpisodeId, 1, 4), refresher.Ahead);
        Assert.Equal(new RefresherReturnDto(2, Now.AddDays(20), true), refresher.Returns);
        Assert.InRange(refresher.PlanMinutes, 30, 120);
        Assert.Contains(refresher.Plan, p => p.EpisodeId == episodes[2].EpisodeId);
        Assert.Equal((30, 30), (one.BudgetMinutes, one.PlanMinutes));
        Assert.Equal(HttpStatusCode.BadRequest, tooShort);
    }

    [Fact]
    public async Task Worth_going_back_compares_what_the_member_left_with_what_came_after()
    {
        var show = Show("Second Wind");
        var episodes = Enumerable.Range(1, 8).Select(n => Episode(show, 1, n, Now.AddDays(-400 + 7 * n), 30, n <= 4 ? 6.0 : 8.0)).ToList();
        var member = await MemberWithAsync((db, me) =>
        {
            db.Shows.Add(show);
            db.Episodes.AddRange(episodes);
            db.Watches.AddRange(episodes.Take(4).Select(e => Watch(me, e, Now.AddDays(-60))));
        });
        var stillWatching = await MemberWithAsync((db, me) => db.Watches.AddRange(episodes.Take(4).Select(e => Watch(me, e, Now.AddDays(-3)))));

        var comeback = await AnalyticsApp.GetAsync<ComebackDto>(member, $"/api/v1/shows/{show.ShowId}/comeback");
        var none = await AnalyticsApp.StatusAsync(stillWatching, $"/api/v1/shows/{show.ShowId}/comeback");

        Assert.Equal((4, 8, "better", 6.0, 8.0, 4, 120), (comeback.Watched, comeback.Aired, comeback.Verdict, comeback.BeforeYouStopped, comeback.Ahead, comeback.AheadEpisodes, comeback.AheadMinutes));
        Assert.Equal(new ComebackEpisodeDto(episodes[3].EpisodeId, 1, 4, "Episode 4"), comeback.StoppedAt);
        Assert.Equal(new ComebackFromDto(1, true, 8.0), comeback.BetterFrom);
        Assert.Equal(HttpStatusCode.NoContent, none);
    }

    [Fact]
    public async Task Known_faces_are_a_shows_cast_the_member_has_seen_in_something_else()
    {
        var (show, seen) = (Show("Saltmarsh"), Show("Low Tide"));
        var (mara, tom) = (Guid.NewGuid(), Guid.NewGuid());
        var seenEpisodes = Enumerable.Range(1, 3).Select(n => Episode(seen, 1, n, Now.AddDays(-300 + n))).ToList();
        var member = await MemberWithAsync((db, me) =>
        {
            db.Shows.AddRange(show, seen);
            db.Episodes.AddRange(seenEpisodes);
            db.Cast.AddRange(
                new CastCopy { ShowId = show.ShowId, PersonName = "Mara Voss", PersonId = mara, Character = "Dr. Lin", Order = 0 },
                new CastCopy { ShowId = show.ShowId, PersonName = "Tom Hale", PersonId = tom, Character = "Sam", Order = 1 },
                new CastCopy { ShowId = seen.ShowId, PersonName = "Mara Voss", PersonId = mara, Character = "Captain Reyes", Order = 2 });
            db.Watches.Add(Watch(me, seenEpisodes[0], Now.AddDays(-100)));
        });
        var stranger = await MemberWithAsync((_, _) => { });

        var faces = await AnalyticsApp.GetAsync<KnownFacesDto>(member, $"/api/v1/shows/{show.ShowId}/known-faces");
        var none = await AnalyticsApp.GetAsync<KnownFacesDto>(stranger, $"/api/v1/shows/{show.ShowId}/known-faces");

        Assert.Equal((show.ShowId, 2), (faces.ShowId, faces.CastCount));
        Assert.Equal([new KnownFromDto(seen.ShowId, "Low Tide", null, "Captain Reyes", 1, 3, false)], Assert.Single(faces.People).From);
        Assert.Equal((mara, "Mara Voss", "Dr. Lin"), (faces.People[0].PersonId, faces.People[0].Name, faces.People[0].Character));
        Assert.Equal((2, 0), (none.CastCount, none.People.Count));
    }
}
