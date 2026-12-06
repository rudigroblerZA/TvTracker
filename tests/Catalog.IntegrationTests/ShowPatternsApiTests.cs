using System.Net;
using System.Net.Http.Json;
using Catalog.API.Apis;
using Catalog.Data;
using Microsoft.EntityFrameworkCore;
using TvTracker.IntegrationEvents;

namespace Catalog.IntegrationTests;

/// <summary>
/// The endpoints that read a pattern out of a show's episodes and cast (episode lengths, the waits between seasons, how
/// old the cast is) and the where-to-watch click, asked over HTTP (<see cref="CatalogApp"/>). Two shows: one that ended,
/// came back after seven years with episodes twice as long and a child actor grown up; one still running, a long way
/// into a wait with its next season dated.
/// </summary>
public sealed class ShowPatternsApiTests(CatalogApp app) : IClassFixture<CatalogApp>, IAsyncLifetime
{
    private static readonly Guid MapleStreet = Guid.NewGuid(), SlowBurn = Guid.NewGuid(), Unaired = Guid.NewGuid();
    private static readonly Guid Child = Guid.NewGuid();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await using var db = app.Context();
        if (await db.Shows.AnyAsync(Ct))
        {
            return;
        }

        var maple = new Show
        {
            Id = MapleStreet,
            Source = "test",
            ExternalId = "1",
            Title = "Maple Street",
            Popularity = 95,
            Status = ShowStatus.Ended,
            Keywords = ["scripted"],
            Cast =
            [
                Member(Child, "Robin Vale", "Sam", new DateOnly(1999, 5, 1), 0),
                Member(Guid.NewGuid(), "Ada Lind", "June", new DateOnly(1970, 1, 1), 1),
                Member(Guid.NewGuid(), "Omar Reed", "Walt", new DateOnly(1975, 6, 1), 2),
                Member(Guid.NewGuid(), "Lena Park", "Iris", new DateOnly(1980, 12, 31), 3),
                Member(Guid.NewGuid(), "Hugh Marsh", "Grandpa", new DateOnly(1950, 1, 1), 4, died: new DateOnly(2015, 2, 1)),
            ],
            WatchProviders = [new WatchProvider { Id = Guid.NewGuid(), Region = "US", ProviderName = "Streamly", Type = WatchProviderType.Stream, Url = "https://streamly.test/" }],
        };
        Season(maple, 1, new DateTimeOffset(2010, 1, 5, 20, 0, 0, TimeSpan.Zero), 22);
        Season(maple, 2, new DateTimeOffset(2011, 1, 4, 20, 0, 0, TimeSpan.Zero), 24);
        Season(maple, 3, new DateTimeOffset(2018, 3, 6, 20, 0, 0, TimeSpan.Zero), 45);

        var slow = new Show { Id = SlowBurn, Source = "test", ExternalId = "2", Title = "Slow Burn", Popularity = 92, Status = ShowStatus.Renewed, Keywords = ["scripted"] };
        Season(slow, 1, CatalogApp.Now.AddDays(-800), 50);
        Season(slow, 2, CatalogApp.Now.AddDays(30), 50);

        db.Shows.AddRange(maple, slow, new Show { Id = Unaired, Source = "test", ExternalId = "3", Title = "Not Yet", Status = ShowStatus.Upcoming });
        await db.SaveChangesAsync(Ct);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Episodes_that_doubled_in_length_are_called_longer_with_the_season_they_jumped_at()
    {
        var lengths = await app.GetAsync<EpisodeLengthsDto>($"/api/v1/shows/{MapleStreet}/episode-lengths");

        Assert.Equal(("longer", 22, 45), (lengths.Verdict, lengths.FirstMinutes, lengths.LastMinutes));
        Assert.Equal(new SeasonJumpDto(2, 3, 24, 45), lengths.Jump);
        Assert.Equal([(1, 3, 66), (2, 3, 72), (3, 3, 135)], lengths.Seasons.Select(s => (s.Number, s.Episodes, s.TotalMinutes)));
    }

    [Fact]
    public async Task A_show_with_one_aired_season_has_no_lengths_to_compare()
    {
        using var response = await app.Client.GetAsync($"/api/v1/shows/{SlowBurn}/episode-lengths", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task The_lists_of_changed_lengths_put_a_show_under_longer_or_shorter()
    {
        var lists = await app.GetAsync<EpisodeLengthListsDto>("/api/v1/episode-lengths");

        var longer = Assert.Single(lists.Longer);
        Assert.Equal(("Maple Street", 1, 3, 1.05), (longer.Title, longer.FirstSeason, longer.LastSeason, longer.Change));
        Assert.Empty(lists.Shorter);
    }

    [Fact]
    public async Task The_waits_between_seasons_are_counted_in_days_and_the_longest_named()
    {
        var gaps = await app.GetAsync<SeasonGapsDto>($"/api/v1/shows/{MapleStreet}/season-gaps");

        Assert.Equal([(1, 2, 350, false), (2, 3, 2604, false)], gaps.Gaps.Select(g => (g.FromSeason, g.ToSeason, g.Days, g.Scheduled)));
        Assert.Equal(2604, gaps.Longest!.Days);
        // Two waits aren't enough to call one typical, and an ended show isn't waiting for anything.
        Assert.Null(gaps.TypicalDays);
        Assert.Null(gaps.Now);
    }

    [Fact]
    public async Task A_running_show_between_seasons_says_how_long_it_has_been_and_when_it_is_back()
    {
        var gaps = await app.GetAsync<SeasonGapsDto>($"/api/v1/shows/{SlowBurn}/season-gaps");

        Assert.True(Assert.Single(gaps.Gaps).Scheduled);
        Assert.Equal((786, DateOnly.FromDateTime(CatalogApp.Now.AddDays(30).UtcDateTime)), (gaps.Now!.Days, gaps.Now.BackOn!.Value));
    }

    [Fact]
    public async Task The_lists_of_waits_keep_revivals_apart_from_long_waits_and_shows_waiting_now()
    {
        var lists = await app.GetAsync<SeasonGapListsDto>("/api/v1/season-gaps");

        Assert.Equal([("Slow Burn", 816), ("Maple Street", 350)], lists.Longest.Select(s => (s.Title, s.Gap!.Days)));
        Assert.Equal([("Maple Street", 2604)], lists.Revived.Select(s => (s.Title, s.Gap!.Days)));
        Assert.Equal([("Slow Burn", 786)], lists.WaitingNow.Select(s => (s.Title, s.Now!.Days)));
    }

    [Fact]
    public async Task Cast_ages_are_at_the_latest_episode_with_who_grew_up_on_screen_and_who_died_during_the_run()
    {
        var ages = await app.GetAsync<CastAgesDto>($"/api/v1/shows/{MapleStreet}/cast-ages");

        Assert.Equal((new DateOnly(2010, 1, 5), new DateOnly(2018, 3, 20), true), (ages.FirstAired, ages.LastAired, ages.Ended));
        Assert.Equal([18, 48, 42, 37, 65], ages.Members.Select(m => m.AgeAtLatest));
        var child = ages.Members[0];
        Assert.Equal((Child, true, 10), (child.PersonId, child.GrewUp, child.AgeAtStart!.Value));
        Assert.Equal(new DateOnly(2015, 2, 1), ages.Members[^1].DiedAt);
        // The median leaves out the member who died: 18, 37, 42, 48.
        Assert.Equal(39, ages.MedianAge);
    }

    [Fact]
    public async Task A_show_with_no_aired_episodes_or_no_birthdays_has_no_cast_ages()
    {
        using var unaired = await app.Client.GetAsync($"/api/v1/shows/{Unaired}/cast-ages", Ct);
        using var noBirthdays = await app.Client.GetAsync($"/api/v1/shows/{SlowBurn}/cast-ages", Ct);

        Assert.Equal(HttpStatusCode.NotFound, unaired.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, noBirthdays.StatusCode);
    }

    [Fact]
    public async Task The_cast_age_lists_need_two_who_grew_up_but_rank_any_show_with_a_median()
    {
        var lists = await app.GetAsync<CastAgeListsDto>("/api/v1/cast-ages");

        Assert.Empty(lists.GrewUp);
        Assert.Equal([("Maple Street", 2010, 2018, 39)], lists.Youngest.Select(s => (s.Title, s.FirstYear, s.LastYear, s.MedianAge!.Value)));
        Assert.Equal(lists.Youngest.Select(s => s.ShowId), lists.Oldest.Select(s => s.ShowId));
    }

    [Fact]
    public async Task A_where_to_watch_click_answers_with_the_link_and_tells_the_other_services()
    {
        app.Bus.Clear();

        using var response = await app.Client.PostAsJsonAsync("/api/v1/outbound",
            new { showId = MapleStreet, provider = "Streamly", type = 0, region = "us", surface = OutboundSurfaces.WatchNow }, Ct);
        var answer = await response.Content.ReadFromJsonAsync<OutboundDto>(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("https://streamly.test/", answer!.Url, StringComparison.Ordinal);
        Assert.Null(answer.Program);
        var clicked = Assert.Single(app.Bus.Of<OutboundClickedIntegrationEvent>());
        Assert.Equal((answer.ClickId, MapleStreet, "Maple Street", "Streamly", "US", OutboundSurfaces.WatchNow, "signed-out", CatalogApp.Now),
            (clicked.ClickId, clicked.ShowId, clicked.ShowTitle, clicked.Service, clicked.Region, clicked.Surface, clicked.Plan, clicked.ClickedAtUtc));
    }

    [Fact]
    public async Task A_click_on_a_service_the_show_isnt_on_or_from_an_unknown_place_is_refused_and_tells_no_one()
    {
        app.Bus.Clear();

        using var notListed = await app.Client.PostAsJsonAsync("/api/v1/outbound",
            new { showId = MapleStreet, provider = "Elsewhere", type = 0, region = "US", surface = OutboundSurfaces.WatchNow }, Ct);
        using var unknownSurface = await app.Client.PostAsJsonAsync("/api/v1/outbound",
            new { showId = MapleStreet, provider = "Streamly", type = 0, region = "US", surface = "somewhere-else" }, Ct);

        Assert.Equal(HttpStatusCode.NotFound, notListed.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknownSurface.StatusCode);
        Assert.Empty(app.Bus.Of<OutboundClickedIntegrationEvent>());
    }

    /// <summary>
    /// A season of three weekly episodes from <paramref name="first"/>, each <paramref name="minutes"/> long.
    /// </summary>
    private static void Season(Show show, int number, DateTimeOffset first, int minutes)
    {
        show.Seasons.Add(new Season { Id = Guid.NewGuid(), Number = number, Name = $"Season {number}" });
        for (var n = 1; n <= 3; n++)
        {
            var id = Guid.NewGuid();
            show.Episodes.Add(new Episode
            {
                Id = id,
                ExternalId = id.ToString("N"),
                SeasonNumber = number,
                EpisodeNumber = n,
                Title = $"Episode {n}",
                AirsAtUtc = first.AddDays(7 * (n - 1)),
                RuntimeMinutes = minutes,
            });
        }
    }

    private static CastMember Member(Guid id, string name, string character, DateOnly born, int order, DateOnly? died = null) =>
        new() { Person = new Person { Id = id, Name = name, Birthday = born, Deathday = died }, Character = character, Order = order };
}
