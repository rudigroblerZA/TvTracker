using System.Net;
using System.Net.Http.Json;
using Catalog.API.Apis;
using Catalog.Data;
using Microsoft.EntityFrameworkCore;
using TvTracker.IntegrationEvents;

namespace Catalog.IntegrationTests;

/// <summary>
/// Catalog.API's endpoints, asked over HTTP (<see cref="CatalogApp"/>) about a small catalog: a drama with two seasons,
/// a cast and a maker; a comedy in a nanogenre; a show with a near-spelled title; and a long-runner whose 100th episode
/// is ten days off.
/// </summary>
public sealed class CatalogApiTests(CatalogApp app) : IClassFixture<CatalogApp>, IAsyncLifetime
{
    private static readonly Guid Harbour = Guid.NewGuid(), Bakery = Guid.NewGuid(), Patrol = Guid.NewGuid(), LongRunner = Guid.NewGuid();
    private static readonly Guid Ines = Guid.NewGuid(), Kenji = Guid.NewGuid(), Noor = Guid.NewGuid();
    private static readonly Guid Pilot = Guid.NewGuid(), NextUp = Guid.NewGuid();

    private static readonly string[] WatchedTitles = ["Harbour Lights"];

    public async ValueTask InitializeAsync()
    {
        await using var db = app.Context();
        if (await db.Shows.AnyAsync(Ct))
        {
            return;
        }

        var now = CatalogApp.Now;
        db.People.AddRange(
            new Person { Id = Ines, Name = "Ines Castro", Birthday = new DateOnly(1986, 6, 15), Country = "Portugal" },
            new Person { Id = Kenji, Name = "Kenji Mori", Birthday = new DateOnly(1990, 6, 15), Deathday = new DateOnly(2024, 1, 1) },
            new Person { Id = Noor, Name = "Noor Haddad", CareerShows = 12, CareerCreated = 3, CareerNotableShows = ["Harbour Lights", "Salt Road"] });

        db.Shows.Add(new Show
        {
            Id = Harbour,
            Source = "test",
            ExternalId = "1",
            Title = "Harbour Lights",
            Popularity = 90,
            TmdbId = 4242,
            TmdbRating = 8.44,
            TmdbVotes = 250,
            Status = ShowStatus.Airing,
            Network = "BBC One",
            Genres = ["Drama"],
            Keywords = ["scripted"],
            FirstAirDate = new DateOnly(2020, 1, 10),
            Tags = ["bingeable"],
            Seasons =
            [
                new Season { Id = Guid.NewGuid(), Number = 1, Name = "Season 1" },
                new Season { Id = Guid.NewGuid(), Number = 2, Name = "Season 2" },
            ],
            Episodes =
            [
                Episode(Pilot, 1, 1, "Low Tide", now.AddYears(-6), 7.5),
                Episode(Guid.NewGuid(), 1, 2, "The Ferry", now.AddYears(-6).AddDays(7), 8.0),
                Episode(Guid.NewGuid(), 1, 3, "Storm Warning", now.AddYears(-6).AddDays(14), 9.5),
                Episode(Guid.NewGuid(), 2, 1, "Back to Port", now.AddDays(-14), 6.0),
                Episode(Guid.NewGuid(), 2, 2, "Fog", now.AddDays(-7), 8.5),
                Episode(Guid.NewGuid(), 2, 3, "The Lighthouse", now.AddDays(-1), 8.8),
                Episode(NextUp, 2, 4, "Open Water", now.AddDays(2), null),
            ],
            Cast =
            [
                new CastMember { PersonId = Ines, Character = "Mara Quinn", Order = 0 },
                new CastMember { PersonId = Kenji, Character = "Tom Reyes", Order = 1 },
            ],
            Creatives = [new ShowCreative { PersonId = Noor, Roles = ["Creator"], Order = 0 }],
        });
        db.Shows.Add(new Show
        {
            Id = Bakery,
            Source = "test",
            ExternalId = "2",
            Title = "Night Bakery",
            Popularity = 50,
            // Too few votes to show.
            TmdbId = 4343,
            TmdbRating = 10,
            TmdbVotes = 3,
            Status = ShowStatus.Ended,
            Genres = ["Comedy"],
            Nanogenres = ["baking-comedy"],
            PosterUrl = "https://img.test/bakery.jpg",
            FirstAirDate = new DateOnly(2015, 3, 1),
            Cast = [new CastMember { PersonId = Ines, Character = "Bea", Order = 2 }],
        });
        db.Shows.Add(new Show { Id = Patrol, Source = "test", ExternalId = "3", Title = "Harbor Patrol", Popularity = 10, Genres = ["Drama", "Crime"] });
        db.Nanogenres.Add(new Nanogenre { Slug = "baking-comedy", Name = "Baking comedy", Source = "genres", ShowCount = 1 });

        // Four seasons of 25: the 100th episode is the last, ten days from now.
        var longRunner = new Show { Id = LongRunner, Source = "test", ExternalId = "4", Title = "Ward Nine", Popularity = 30, Keywords = ["scripted"] };
        for (var n = 1; n <= 100; n++)
        {
            longRunner.Episodes.Add(Episode(Guid.NewGuid(), (n - 1) / 25 + 1, (n - 1) % 25 + 1, $"Shift {n}", now.AddDays(10 - (100 - n) * 7), null));
        }
        db.Shows.Add(longRunner);
        await db.SaveChangesAsync(Ct);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task The_numbers_count_the_catalog()
    {
        Assert.Equal(new CatalogNumbersDto(4, 107, 3), await app.GetAsync<CatalogNumbersDto>("/api/v1/numbers"));
    }

    [Fact]
    public async Task Trending_lists_shows_most_popular_first()
    {
        var trending = await app.GetAsync<List<ShowSummaryDto>>("/api/v1/shows/trending");

        Assert.Equal([Harbour, Bakery, LongRunner, Patrol], trending.Select(s => s.Id));
        Assert.Equal(2020, trending[0].Year);
    }

    [Fact]
    public async Task A_batch_of_shows_comes_back_in_the_order_asked_without_the_unknown_ones()
    {
        var shows = await app.GetAsync<List<ShowSummaryDto>>($"/api/v1/shows/batch?ids={Patrol},{Guid.NewGuid()},not-an-id,{Harbour},{Patrol}");

        Assert.Equal([Patrol, Harbour], shows.Select(s => s.Id));
    }

    [Fact]
    public async Task Search_finds_a_title_and_then_one_spelled_nearly_like_it()
    {
        var found = await app.GetAsync<PagedResult<ShowSummaryDto>>("/api/v1/shows?search=harbour");

        Assert.Equal(Harbour, found.Items[0].Id);
        Assert.Contains(found.Items, s => s.Id == Patrol);
        Assert.DoesNotContain(found.Items, s => s.Id == Bakery);
    }

    [Fact]
    public async Task Search_narrows_by_genre_and_status()
    {
        var dramas = await app.GetAsync<PagedResult<ShowSummaryDto>>("/api/v1/shows?genre=Drama");
        var airingDramas = await app.GetAsync<PagedResult<ShowSummaryDto>>("/api/v1/shows?genre=Drama&status=Airing");

        Assert.Equal([Harbour, Patrol], dramas.Items.Select(s => s.Id));
        Assert.Equal([Harbour], airingDramas.Items.Select(s => s.Id));
    }

    [Fact]
    public async Task Search_by_nanogenre_lists_its_shows()
    {
        var found = await app.GetAsync<PagedResult<ShowSummaryDto>>("/api/v1/shows?nanogenre=baking-comedy");

        Assert.Equal([Bakery], found.Items.Select(s => s.Id));
    }

    [Fact]
    public async Task Search_by_tag_is_for_members_only()
    {
        using var visitor = await app.Client.GetAsync("/api/v1/shows?tags=bingeable", Ct);
        using var member = app.ClientFor("member-1");
        var found = await member.GetFromJsonAsync<PagedResult<ShowSummaryDto>>("/api/v1/shows?tags=bingeable", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, visitor.StatusCode);
        Assert.Equal([Harbour], found!.Items.Select(s => s.Id));
    }

    [Fact]
    public async Task A_page_size_out_of_range_is_brought_into_it()
    {
        var found = await app.GetAsync<PagedResult<ShowSummaryDto>>("/api/v1/shows?page=0&pageSize=5000");

        Assert.Equal((1, 100, 4), (found.Page, found.PageSize, found.TotalCount));
    }

    [Fact]
    public async Task Suggestions_are_titles_that_contain_what_was_typed()
    {
        var suggested = await app.GetAsync<List<ShowSummaryDto>>("/api/v1/shows/suggest?q=bake");

        Assert.Equal([Bakery], suggested.Select(s => s.Id));
    }

    [Fact]
    public async Task A_term_longer_than_any_title_gets_no_suggestions()
    {
        var longest = "bake" + new string(' ', Catalog.Search.ShowSearch.MaxSuggestTermLength - 4);
        var tooLong = longest + " ";

        Assert.Equal([Bakery], (await app.GetAsync<List<ShowSummaryDto>>($"/api/v1/shows/suggest?q={Uri.EscapeDataString(longest)}")).Select(s => s.Id));
        Assert.Empty(await app.GetAsync<List<ShowSummaryDto>>($"/api/v1/shows/suggest?q={Uri.EscapeDataString(tooLong)}"));
    }

    [Fact]
    public async Task Suggestions_are_rate_limited_for_each_visitor_well_past_what_typing_asks_for()
    {
        // The allowance as deployed: a burst of 60 for one address, which typing (four requests a second at most) never uses up.
        var allowed = new Catalog.API.Services.SearchRateLimitOptions().SuggestPerClientBurst;
        async Task<HttpStatusCode> SuggestAsync(string address)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/shows/suggest?q=b");
            request.Headers.Add("X-Forwarded-For", address);
            using var response = await app.Client.SendAsync(request, Ct);
            return response.StatusCode;
        }

        for (var asked = 0; asked < allowed; asked++)
        {
            Assert.Equal(HttpStatusCode.OK, await SuggestAsync("203.0.113.50"));
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, await SuggestAsync("203.0.113.50"));
        // Another visitor has an allowance of their own, and search's is counted apart.
        Assert.Equal(HttpStatusCode.OK, await SuggestAsync("203.0.113.51"));
        using var search = new HttpRequestMessage(HttpMethod.Get, "/api/v1/shows?import=false");
        search.Headers.Add("X-Forwarded-For", "203.0.113.50");
        using var searched = await app.Client.SendAsync(search, Ct);
        Assert.Equal(HttpStatusCode.OK, searched.StatusCode);
    }

    [Fact]
    public async Task A_show_comes_with_its_seasons_cast_makers_and_the_episodes_either_side_of_now()
    {
        var show = await app.GetAsync<ShowDetailDto>($"/api/v1/shows/{Harbour}");

        Assert.Equal(("Harbour Lights", "BBC One", "US"), (show.Title, show.Network, show.Region));
        Assert.Equal([(1, 3), (2, 4)], show.Seasons.Select(s => (s.Number, s.EpisodeCount)));
        Assert.Equal(["Ines Castro", "Kenji Mori"], show.Cast.Select(c => c.Name));
        Assert.Equal(("Open Water", EpisodeLabel.SeasonFinale), (show.NextEpisode!.Title, show.NextEpisode.Label));
        Assert.Equal("The Lighthouse", show.LastEpisode!.Title);
        var maker = Assert.Single(show.Creatives!);
        Assert.Equal(("Noor Haddad", true), (maker.Name, maker.Career!.Prolific));
        // A maker's notable shows leave out the one being looked at.
        Assert.Equal(["Salt Road"], maker.Career.NotableShows);
    }

    [Fact]
    public async Task A_show_comes_with_tmdbs_rating_once_enough_have_voted()
    {
        var rated = await app.GetAsync<ShowDetailDto>($"/api/v1/shows/{Harbour}");
        var barely = await app.GetAsync<ShowDetailDto>($"/api/v1/shows/{Bakery}");
        var never = await app.GetAsync<ShowDetailDto>($"/api/v1/shows/{Patrol}");

        Assert.Equal(new TmdbRatingDto(8.4, 250, "https://www.themoviedb.org/tv/4242"), rated.Tmdb);
        Assert.Null(barely.Tmdb);
        Assert.Null(never.Tmdb);
    }

    [Fact]
    public async Task A_show_names_its_nanogenres()
    {
        var show = await app.GetAsync<ShowDetailDto>($"/api/v1/shows/{Bakery}?region=gb");

        Assert.Equal("GB", show.Region);
        Assert.Equal([new NanogenreRefDto("baking-comedy", "Baking comedy")], show.Nanogenres);
        Assert.Null(show.NextEpisode);
    }

    [Fact]
    public async Task A_show_season_episode_or_person_the_catalog_doesnt_have_is_not_found()
    {
        foreach (var url in new[]
        {
            $"/api/v1/shows/{Guid.NewGuid()}", $"/api/v1/shows/{Harbour}/seasons/9", $"/api/v1/episodes/{Guid.NewGuid()}", $"/api/v1/people/{Guid.NewGuid()}",
            "/api/v1/nanogenres/no-such",
        })
        {
            using var response = await app.Client.GetAsync(url, Ct);
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{url} answered {(int)response.StatusCode}");
        }
    }

    [Fact]
    public async Task A_season_lists_its_episodes_in_order_with_premiere_and_finale_marked()
    {
        var season = await app.GetAsync<SeasonDetailDto>($"/api/v1/shows/{Harbour}/seasons/1");

        Assert.Equal(["Low Tide", "The Ferry", "Storm Warning"], season.Episodes.Select(e => e.Title));
        Assert.Equal([EpisodeLabel.SeriesPremiere, EpisodeLabel.None, EpisodeLabel.SeasonFinale], season.Episodes.Select(e => e.Label));
    }

    [Fact]
    public async Task An_episode_knows_its_place_in_its_season()
    {
        var episode = await app.GetAsync<EpisodeDto>($"/api/v1/episodes/{Pilot}");

        Assert.Equal((Harbour, "Low Tide", EpisodeLabel.SeriesPremiere), (episode.ShowId, episode.Title, episode.Label));
    }

    [Fact]
    public async Task People_are_found_by_part_of_a_name_with_what_they_are_known_for()
    {
        var found = await app.GetAsync<List<PersonMatchDto>>("/api/v1/people/search?q=castro");
        var tooShort = await app.GetAsync<List<PersonMatchDto>>("/api/v1/people/search?q=ca");
        // A maker who was never in a cast isn't an actor to find.
        var maker = await app.GetAsync<List<PersonMatchDto>>("/api/v1/people/search?q=haddad");

        var ines = Assert.Single(found);
        Assert.Equal(Ines, ines.Id);
        Assert.Equal(["Harbour Lights", "Night Bakery"], ines.KnownFor);
        Assert.Empty(tooShort);
        Assert.Empty(maker);
    }

    [Fact]
    public async Task A_person_comes_with_their_roles_newest_show_first_and_what_they_made()
    {
        var ines = await app.GetAsync<PersonDetailDto>($"/api/v1/people/{Ines}");
        var noor = await app.GetAsync<PersonDetailDto>($"/api/v1/people/{Noor}");

        Assert.Equal(("Ines Castro", "Portugal"), (ines.Name, ines.Country));
        Assert.Equal([("Harbour Lights", "Mara Quinn"), ("Night Bakery", "Bea")], ines.Credits.Select(c => (c.Show.Title, c.Character!)));
        Assert.Empty(noor.Credits);
        Assert.Equal(["Creator"], Assert.Single(noor.Made!).Roles);
        Assert.Equal(12, noor.Career!.Shows);
    }

    [Fact]
    public async Task The_schedule_lists_episodes_airing_in_the_range_soonest_first()
    {
        var from = Uri.EscapeDataString(CatalogApp.Now.ToString("O"));
        var to = Uri.EscapeDataString(CatalogApp.Now.AddDays(14).ToString("O"));

        var all = await app.GetAsync<List<ScheduleItemDto>>($"/api/v1/schedule?from={from}&to={to}");
        var one = await app.GetAsync<List<ScheduleItemDto>>($"/api/v1/schedule?from={from}&to={to}&showIds={LongRunner}");

        Assert.Equal([("Harbour Lights", "Open Water"), ("Ward Nine", "Shift 99"), ("Ward Nine", "Shift 100")], all.Select(i => (i.ShowTitle, i.Episode.Title)));
        Assert.All(one, i => Assert.Equal(LongRunner, i.ShowId));
        Assert.Equal(2, one.Count);
    }

    [Fact]
    public async Task A_schedule_range_that_is_backwards_or_over_62_days_is_refused()
    {
        var from = Uri.EscapeDataString(CatalogApp.Now.ToString("O"));

        using var backwards = await app.Client.GetAsync($"/api/v1/schedule?from={from}&to={Uri.EscapeDataString(CatalogApp.Now.AddDays(-1).ToString("O"))}", Ct);
        using var tooLong = await app.Client.GetAsync($"/api/v1/schedule?from={from}&to={Uri.EscapeDataString(CatalogApp.Now.AddDays(63).ToString("O"))}", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, backwards.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
    }

    [Fact]
    public async Task Genres_are_every_genre_a_show_has_in_order()
    {
        Assert.Equal(["Comedy", "Crime", "Drama"], await app.GetAsync<List<string>>("/api/v1/genres"));
        Assert.Equal([Patrol], (await app.GetAsync<PagedResult<ShowSummaryDto>>("/api/v1/genres/Crime/shows")).Items.Select(s => s.Id));
    }

    [Fact]
    public async Task Nanogenres_come_with_posters_of_their_shows()
    {
        var all = await app.GetAsync<List<NanogenreDto>>("/api/v1/nanogenres");
        var one = await app.GetAsync<NanogenreDetailDto>("/api/v1/nanogenres/baking-comedy");

        Assert.Equal(new NanogenreDto("baking-comedy", "Baking comedy", 1, ["https://img.test/bakery.jpg"]), all.Single(), NanogenreComparer.Instance);
        Assert.Equal([Bakery], one.Shows.Select(s => s.Id));
    }

    [Fact]
    public async Task A_milestone_episode_coming_up_is_listed_without_its_title()
    {
        var milestones = await app.GetAsync<MilestonesDto>("/api/v1/milestones");

        var hundredth = Assert.Single(milestones.Upcoming);
        Assert.Equal((LongRunner, "Ward Nine", 100, 4, 25, true), (hundredth.ShowId, hundredth.Title, hundredth.Number, hundredth.Season, hundredth.Episode, hundredth.Story));
        Assert.Equal(CatalogApp.Now.AddDays(10), hundredth.AirsAtUtc);
        Assert.Empty(milestones.Reached);
    }

    [Fact]
    public async Task Birthdays_today_give_the_age_and_mark_a_round_one_for_the_living()
    {
        var today = await app.GetAsync<BirthdaysDto>("/api/v1/birthdays");
        var anotherDay = await app.GetAsync<BirthdaysDto>("/api/v1/birthdays?date=2026-06-16");

        Assert.Equal(new DateOnly(2026, 6, 15), today.Date);
        // Ines is in two shows, so she leads; she turns 40. Kenji would have been 36.
        Assert.Equal([("Ines Castro", 40, true, 2), ("Kenji Mori", 36, false, 1)], today.People.Select(p => (p.Name, p.Turns, p.Milestone, p.Shows)));
        Assert.Equal(("Harbour Lights", "Mara Quinn"), (today.People[0].KnownFor.Title, today.People[0].KnownFor.Character));
        Assert.Empty(anotherDay.People);
    }

    [Fact]
    public async Task A_birthday_date_outside_1900_to_2200_is_refused()
    {
        using var response = await app.Client.GetAsync("/api/v1/birthdays?date=1850-01-01", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task The_episode_grid_names_the_best_the_weakest_and_marks_what_hasnt_aired()
    {
        var grid = await app.GetAsync<EpisodeGridDto>($"/api/v1/shows/{Harbour}/episode-grid");

        Assert.Equal([(1, 8.3), (2, 7.8)], grid.Seasons.Select(s => (s.Number, s.Average!.Value)));
        Assert.Equal(("Storm Warning", "Back to Port"), (grid.Best!.Title, grid.Weakest!.Title));
        // The best five in a row: episodes 2 to 6 beat 1 to 5.
        Assert.Equal(("The Ferry", "The Lighthouse", 8.16), (grid.BestRun!.From.Title, grid.BestRun.To.Title, grid.BestRun.Average));
        Assert.False(grid.Seasons[1].Episodes[^1].Aired);
    }

    [Fact]
    public async Task A_show_with_too_few_rated_episodes_has_no_grid()
    {
        using var response = await app.Client.GetAsync($"/api/v1/shows/{LongRunner}/episode-grid", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task An_endpoint_whose_flag_is_off_answers_as_if_it_werent_there()
    {
        using var member = app.ClientFor(CatalogApp.MemberWithoutFlags);
        using var closed = await member.GetAsync("/api/v1/milestones", Ct);
        using var open = await app.Client.GetAsync("/api/v1/milestones", Ct);

        Assert.Equal(HttpStatusCode.NotFound, closed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, open.StatusCode);
    }

    [Fact]
    public async Task Resolving_watch_history_needs_a_member()
    {
        using var response = await app.Client.PostAsJsonAsync("/api/v1/history/resolve", new { shows = WatchedTitles }, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Comparing_taste_is_for_other_services_not_members()
    {
        using var member = app.ClientFor("member-1");
        using var asVisitor = await app.Client.PostAsJsonAsync("/api/v1/shows/taste-match", new { }, Ct);
        using var asMember = await member.PostAsJsonAsync("/api/v1/shows/taste-match", new { }, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, asVisitor.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, asMember.StatusCode);
    }

    private static Episode Episode(Guid id, int season, int number, string title, DateTimeOffset airs, double? rating) => new()
    {
        Id = id,
        ExternalId = id.ToString("N"),
        SeasonNumber = season,
        EpisodeNumber = number,
        Title = title,
        AirsAtUtc = airs,
        ExternalRating = rating,
        RuntimeMinutes = 45,
    };

    private sealed class NanogenreComparer : IEqualityComparer<NanogenreDto>
    {
        public static readonly NanogenreComparer Instance = new();

        public bool Equals(NanogenreDto? x, NanogenreDto? y) =>
            x is not null && y is not null && (x.Slug, x.Name, x.ShowCount) == (y.Slug, y.Name, y.ShowCount) && x.Posters.SequenceEqual(y.Posters);

        public int GetHashCode(NanogenreDto obj) => obj.Slug.GetHashCode(StringComparison.Ordinal);
    }
}
