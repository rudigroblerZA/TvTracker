using System.Net;
using System.Text;
using Catalog.Data;
using Catalog.SyncWorker.Providers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using TvTracker.IntegrationEvents;

namespace Catalog.UnitTests;

/// <summary>
/// The TVmaze provider against canned answers: which shows it lists, how it reads a show and a person's credits, and
/// what it does when TVmaze fails part of a show.
/// </summary>
public class TvMazeProviderTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// TVmaze, as far as these tests go: an answer per path (the last one wins), 404 for any other, and what was asked.
    /// </summary>
    private sealed class FakeTvMaze : HttpMessageHandler
    {
        private readonly List<(Func<Uri, bool> Matches, HttpStatusCode Status, string Body)> answers = [];

        public List<string> Requests { get; } = [];

        public FakeTvMaze On(string path, string json, HttpStatusCode status = HttpStatusCode.OK) => On(u => u.AbsolutePath == path, json, status);

        public FakeTvMaze On(Func<Uri, bool> matches, string json, HttpStatusCode status = HttpStatusCode.OK)
        {
            answers.Add((matches, status, json));
            return this;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            lock (Requests)
            {
                Requests.Add(Uri.UnescapeDataString(uri.PathAndQuery));
            }
            var (_, status, body) = answers.LastOrDefault(a => a.Matches(uri), (_ => true, HttpStatusCode.NotFound, "{}"));
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private static bool Embedded(Uri uri) => uri.Query.Contains("embed", StringComparison.Ordinal);

    private static (TvMazeCatalogProvider Provider, TvMazeEmbedOutage Outage, FakeTimeProvider Time) Provider(FakeTvMaze tvmaze, Action<TvMazeOptions>? configure = null)
    {
        var options = new TvMazeOptions();
        configure?.Invoke(options);
        var time = new FakeTimeProvider(Now);
        var outage = new TvMazeEmbedOutage(time);
        var http = new HttpClient(tvmaze) { BaseAddress = new Uri("https://tvmaze.test/") };
        return (new TvMazeCatalogProvider(http, Options.Create(options), outage, time, NullLogger<TvMazeCatalogProvider>.Instance), outage, time);
    }

    private const string Show = """
        {
          "id": 7, "name": "Harbour Lights", "type": "Scripted", "language": "English", "genres": ["Drama", "Mystery"],
          "status": "Running", "premiered": "2024-03-01", "weight": 93, "officialSite": null,
          "network": { "name": "BBC One", "country": { "name": "United Kingdom", "code": "GB" } },
          "image": { "medium": "https://img.test/m.jpg", "original": "https://img.test/o.jpg" },
          "summary": "<p>A <b>lighthouse</b> keeper &amp; her town.</p>",
          "rating": { "average": 8.1 },
          "externals": { "imdb": "tt1234567" }
        }
        """;

    private const string Episodes = """
        [
          { "id": 101, "name": "Pilot", "season": 1, "number": 1, "airstamp": "2024-03-01T21:00:00+01:00", "runtime": 58, "summary": "<p>It begins.</p>", "rating": { "average": 7.9 } },
          { "id": 102, "name": "", "season": 1, "number": 2, "airstamp": null, "runtime": null, "summary": null, "rating": null },
          { "id": 103, "name": "A special", "season": 1, "number": null, "airstamp": "2024-03-05T21:00:00+00:00" }
        ]
        """;

    private const string Seasons = """
        [
          { "number": 1, "name": "", "premiereDate": "2024-03-01", "summary": null },
          { "number": 2, "name": "The Return", "premiereDate": "2025-04-10", "summary": "<p>Back again.</p>" },
          { "number": 3, "name": null, "premiereDate": null, "summary": null }
        ]
        """;

    private const string Cast = """
        [
          { "person": { "id": 1, "name": "Ada Finch", "image": { "medium": "https://img.test/ada.jpg" }, "birthday": "1980-02-03", "gender": "Female", "country": { "name": "Ireland", "code": "IE" } }, "character": { "id": 11, "name": "Mara" } },
          { "person": { "id": 1, "name": "Ada Finch" }, "character": { "id": 12, "name": "Mara's twin" } },
          { "person": { "id": null, "name": "Tom Reed" }, "character": null },
          { "person": { "id": 3, "name": " " }, "character": { "id": 13, "name": "Nobody" } }
        ]
        """;

    private const string Images = """
        [
          { "type": "background", "main": false, "resolutions": { "original": { "url": "https://img.test/bg-other.jpg" } } },
          { "type": "background", "main": true, "resolutions": { "original": { "url": "https://img.test/bg-main.jpg" } } },
          { "type": "banner", "main": false, "resolutions": { "original": { "url": "https://img.test/banner.jpg" } } },
          { "type": "poster", "main": true, "resolutions": null }
        ]
        """;

    private const string Crew = """
        [
          { "type": "Executive Producer", "person": { "id": 21, "name": "Exec Only" } },
          { "type": "Executive Producer", "person": { "id": 20, "name": "Nell Ward", "image": { "medium": "https://img.test/nell.jpg" } } },
          { "type": "Creator", "person": { "id": 20, "name": "Nell Ward" } },
          { "type": "Composer", "person": { "id": 22, "name": "Not A Maker" } },
          { "type": "Creator", "person": null }
        ]
        """;

    private static string ShowWithEmbeds => Show.TrimEnd().TrimEnd('}') + $$""", "_embedded": { "episodes": {{Episodes}}, "seasons": {{Seasons}}, "cast": {{Cast}}, "images": {{Images}} } }""";

    private static FakeTvMaze WholeShow() => new FakeTvMaze()
        .On("/shows/7", Show)
        .On(u => u.AbsolutePath == "/shows/7" && Embedded(u), ShowWithEmbeds)
        .On("/shows/7/episodes", Episodes)
        .On("/shows/7/seasons", Seasons)
        .On("/shows/7/cast", Cast)
        .On("/shows/7/images", Images)
        .On("/shows/7/crew", Crew);

    [Fact]
    public async Task Featured_shows_are_whats_airing_most_popular_first_without_news_and_dailies()
    {
        var tvmaze = new FakeTvMaze()
            .On(u => u.AbsolutePath == "/schedule" && u.Query.Contains("country=US", StringComparison.Ordinal), """
                [
                  { "show": { "id": 1, "weight": 50, "type": "Scripted" } },
                  { "show": { "id": 2, "weight": 99, "type": "News" } },
                  { "show": { "id": 3, "weight": 98, "type": "Scripted", "schedule": { "days": ["Monday", "Tuesday", "Wednesday", "Thursday"] } } },
                  { "show": null }
                ]
                """)
            .On(u => u.AbsolutePath == "/schedule" && u.Query.Contains("country=GB", StringComparison.Ordinal), """
                [ { "show": { "id": 1, "weight": 50 } }, { "show": { "id": 4, "weight": 70 } } ]
                """)
            .On("/schedule/web", """
                [ { "_embedded": { "show": { "id": 5, "weight": 90 } } }, { "_embedded": { "show": { "id": 6, "weight": 10 } } } ]
                """);
        var (provider, _, _) = Provider(tvmaze, o => o.FeaturedCount = 3);

        var ids = await provider.GetFeaturedShowIdsAsync(Ct);

        Assert.Equal(["5", "4", "1"], ids);
    }

    [Fact]
    public async Task Popular_shows_are_read_page_by_page_to_the_end_and_ranked_by_weight_then_rating()
    {
        var tvmaze = new FakeTvMaze()
            .On(u => u.PathAndQuery == "/shows?page=0", """[ { "id": 1, "weight": 80, "rating": { "average": 7.0 } }, { "id": 2, "weight": 95 } ]""")
            .On(u => u.PathAndQuery == "/shows?page=1", """[ { "id": 3, "weight": 80, "rating": { "average": 9.0 } }, { "id": 4, "weight": 10 } ]""");
        var (provider, _, _) = Provider(tvmaze);
        var pages = new List<int>();

        var ids = await provider.GetPopularShowIdsAsync(3, pages.Add, Ct);

        Assert.Equal(["2", "3", "1"], ids);
        Assert.Equal([1, 2], pages);
        // The page after the last answered 404, which ends the reading.
        Assert.Equal("/shows?page=2", tvmaze.Requests[^1]);
    }

    [Fact]
    public async Task A_search_gives_ids_best_first_or_a_line_about_each_show()
    {
        var tvmaze = new FakeTvMaze().On("/search/shows", """
            [
              { "score": 0.9, "show": { "id": 7, "name": "Harbour Lights", "type": "Scripted", "language": "English", "premiered": "2024-03-01", "ended": "2025-06-01",
                  "weight": 93, "rating": { "average": 8.1 }, "image": { "original": "https://img.test/o.jpg" },
                  "webChannel": { "name": "Netflix", "country": null } } },
              { "score": 0.5, "show": { "id": 8, "network": { "name": "BBC One", "country": { "code": "GB" } } } },
              { "score": 0.1, "show": null }
            ]
            """);
        var (provider, _, _) = Provider(tvmaze);

        Assert.Equal(["7"], await provider.SearchShowIdsAsync("harbour & lights", 1, Ct));
        var shows = await provider.SearchShowsAsync("harbour", Ct);

        Assert.Equal("/search/shows?q=harbour & lights", tvmaze.Requests[0]);
        Assert.Equal(new ProviderShowSummary("7", "Harbour Lights", "https://img.test/o.jpg", new DateOnly(2024, 3, 1), new DateOnly(2025, 6, 1),
            "Netflix", null, "English", "scripted", 93, 8.1), shows[0]);
        // A show with next to nothing known still gets a title, and its network's country.
        Assert.Equal(("8", "Show 8", "BBC One", "GB"), (shows[1].ExternalId, shows[1].Title, shows[1].Network, shows[1].Country));
        Assert.Equal(2, shows.Count);
    }

    [Fact]
    public async Task What_changed_is_asked_for_the_shortest_window_that_covers_it_and_not_at_all_past_a_month()
    {
        var tvmaze = new FakeTvMaze()
            .On("/updates/shows", """{ "7": 1762000000, "8": 1762003600 }""")
            .On("/updates/people", """{ "20": 1762000000 }""");
        var (provider, _, _) = Provider(tvmaze);

        var shows = await provider.GetChangedShowsAsync(TimeSpan.FromDays(3), Ct);
        var people = await provider.GetChangedPeopleAsync(TimeSpan.FromHours(6), Ct);
        var tooLong = await provider.GetChangedShowsAsync(TimeSpan.FromDays(31), Ct);

        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1762003600), shows!["8"]);
        Assert.Equal(["20"], people!.Keys);
        Assert.Null(tooLong);
        Assert.Equal(["/updates/shows?since=week", "/updates/people?since=day"], tvmaze.Requests);
    }

    [Fact]
    public async Task A_show_is_looked_up_by_another_catalogs_id()
    {
        var tvmaze = new FakeTvMaze().On(u => u.PathAndQuery == "/lookup/shows?thetvdb=81189", """{ "id": 169 }""");
        var (provider, _, _) = Provider(tvmaze);

        Assert.Equal("169", await provider.LookUpShowByTvdbAsync("81189", Ct));
        Assert.Null(await provider.LookUpShowByImdbAsync("tt0000001", Ct));
    }

    [Fact]
    public async Task A_show_is_read_with_its_episodes_seasons_cast_and_images_in_one_call()
    {
        var tvmaze = WholeShow();
        var (provider, outage, _) = Provider(tvmaze);

        var show = await provider.GetShowAsync("7", Ct);

        Assert.NotNull(show);
        Assert.Equal(("7", "Harbour Lights", "A lighthouse keeper & her town.", "https://img.test/o.jpg", "https://img.test/bg-main.jpg", "https://img.test/banner.jpg"),
            (show.ExternalId, show.Title, show.Overview, show.PosterUrl, show.BackdropUrl, show.BannerUrl));
        Assert.Equal((new DateOnly(2024, 3, 1), ShowStatus.Airing, "BBC One", 93, 8.1, "tt1234567"),
            (show.FirstAirDate!.Value, show.Status, show.Network, show.Popularity, show.Rating, show.ImdbId));
        Assert.Equal(["Drama", "Mystery"], show.Genres);
        // TVmaze has no keywords: its type and language stand in.
        Assert.Equal(["scripted", "english"], show.Keywords);
        Assert.Empty(show.SimilarExternalIds);
        Assert.False(show.CastMissing || show.ImagesMissing);
        Assert.False(outage.IsActive);
        // The show and its crew: two requests.
        Assert.Equal(2, tvmaze.Requests.Count);
    }

    [Fact]
    public async Task Episodes_without_a_number_are_left_out_and_a_nameless_one_is_named_by_its_number()
    {
        var (provider, _, _) = Provider(WholeShow());

        var episodes = (await provider.GetShowAsync("7", Ct))!.Episodes;

        Assert.Equal(new ProviderEpisode("101", 1, 1, "Pilot", "It begins.", new DateTimeOffset(2024, 3, 1, 20, 0, 0, TimeSpan.Zero), 58, 7.9), episodes[0]);
        Assert.Equal(new ProviderEpisode("102", 1, 2, "Episode 2", null, null, null, null), episodes[1]);
        Assert.Equal(2, episodes.Count);
    }

    [Fact]
    public async Task A_season_premieres_with_its_first_episode_or_else_on_its_date()
    {
        var (provider, _, _) = Provider(WholeShow());

        var seasons = (await provider.GetShowAsync("7", Ct))!.Seasons;

        Assert.Equal(new ProviderSeason(1, "Season 1", null, new DateTimeOffset(2024, 3, 1, 20, 0, 0, TimeSpan.Zero)), seasons[0]);
        Assert.Equal(new ProviderSeason(2, "The Return", "Back again.", new DateTimeOffset(2025, 4, 10, 0, 0, 0, TimeSpan.Zero)), seasons[1]);
        Assert.Equal(new ProviderSeason(3, "Season 3", null, null), seasons[2]);
    }

    [Fact]
    public async Task An_actor_with_several_characters_is_one_cast_member()
    {
        var (provider, _, _) = Provider(WholeShow());

        var cast = (await provider.GetShowAsync("7", Ct))!.Cast;

        Assert.Equal(("Ada Finch", "Mara / Mara's twin", "https://img.test/ada.jpg"), (cast[0].Name, cast[0].Character, cast[0].PhotoUrl));
        Assert.Equal(["11", "12"], cast[0].CharacterExternalIds);
        Assert.Equal(new ProviderPerson("1", new DateOnly(1980, 2, 3), null, "Female", "Ireland"), cast[0].Person);
        // No id, no character: still in the cast, by name.
        Assert.Equal(("Tom Reed", null, null), (cast[1].Name, cast[1].Character, cast[1].Person));
        // A credit with no name is left out.
        Assert.Equal(2, cast.Count);
    }

    [Fact]
    public async Task The_cast_is_cut_at_the_configured_size()
    {
        var (provider, _, _) = Provider(WholeShow(), o => o.MaxCastMembers = 1);

        Assert.Equal("Ada Finch", Assert.Single((await provider.GetShowAsync("7", Ct))!.Cast).Name);
    }

    [Fact]
    public async Task The_makers_are_creators_first_then_executive_producers_one_entry_each()
    {
        var (provider, _, _) = Provider(WholeShow());

        var creatives = (await provider.GetShowAsync("7", Ct))!.Creatives!;

        Assert.Equal(["Nell Ward", "Exec Only"], creatives.Select(c => c.Name).ToList());
        Assert.Equal(["Creator", "Executive Producer"], creatives[0].Roles);
        Assert.Equal(("https://img.test/nell.jpg", "20"), (creatives[0].PhotoUrl, creatives[0].Person!.ExternalId));
    }

    [Fact]
    public async Task A_show_whose_crew_fails_is_still_read_without_its_makers()
    {
        var (provider, _, _) = Provider(WholeShow().On("/shows/7/crew", "{}", HttpStatusCode.BadGateway));

        var show = await provider.GetShowAsync("7", Ct);

        Assert.Equal("Harbour Lights", show!.Title);
        Assert.Null(show.Creatives);
    }

    [Fact]
    public async Task A_show_TVmaze_doesnt_have_is_nothing()
    {
        var (provider, outage, _) = Provider(new FakeTvMaze());

        Assert.Null(await provider.GetShowAsync("999", Ct));
        Assert.False(outage.IsActive);
    }

    [Theory]
    [InlineData("Ended", "2020-01-01", ShowStatus.Ended)]
    [InlineData("In Development", "2020-01-01", ShowStatus.Upcoming)]
    [InlineData("Running", null, ShowStatus.Upcoming)]
    [InlineData("Running", "2027-01-01", ShowStatus.Upcoming)]
    [InlineData("To Be Determined", "2020-01-01", ShowStatus.Airing)]
    public async Task A_shows_status_goes_by_TVmazes_and_whether_it_has_premiered(string status, string? premiered, ShowStatus expected)
    {
        var date = premiered is null ? "null" : $"\"{premiered}\"";
        var (provider, _, _) = Provider(new FakeTvMaze().On("/shows/7", $$"""{ "id": 7, "status": "{{status}}", "premiered": {{date}} }"""));

        Assert.Equal(expected, (await provider.GetShowAsync("7", Ct))!.Status);
    }

    [Theory]
    [InlineData("tt1234567", "tt1234567")]
    [InlineData("nm1234567", null)]
    [InlineData("tt", null)]
    [InlineData("tt123456789012345", null)]
    public async Task Only_a_well_formed_IMDb_id_is_kept(string imdb, string? kept)
    {
        var (provider, _, _) = Provider(new FakeTvMaze().On("/shows/7", $$"""{ "id": 7, "externals": { "imdb": "{{imdb}}" } }"""));

        Assert.Equal(kept, (await provider.GetShowAsync("7", Ct))!.ImdbId);
    }

    [Fact]
    public async Task A_streaming_services_show_is_watchable_there_in_its_country_or_the_configured_regions()
    {
        var worldwide = new FakeTvMaze().On("/shows/7", """{ "id": 7, "webChannel": { "name": "Netflix", "country": null } }""");
        var oneCountry = new FakeTvMaze().On("/shows/7", """{ "id": 7, "webChannel": { "name": "BBC iPlayer", "country": { "code": "gb" } } }""");
        var broadcast = new FakeTvMaze().On("/shows/7", """{ "id": 7, "network": { "name": "BBC One", "country": { "code": "GB" } } }""");
        List<string> regions = ["US", "GB", "us"];

        var everywhere = (await Provider(worldwide, o => o.WatchRegions = regions).Provider.GetShowAsync("7", Ct))!.WatchOptions;
        var british = (await Provider(oneCountry).Provider.GetShowAsync("7", Ct))!.WatchOptions;
        var none = (await Provider(broadcast).Provider.GetShowAsync("7", Ct))!.WatchOptions;

        Assert.Equal([("US", "Netflix"), ("GB", "Netflix")], everywhere.Select(o => (o.Region, o.ProviderName)).ToList());
        Assert.Equal(("GB", "BBC iPlayer", WatchProviderType.Stream), (british[0].Region, british[0].ProviderName, british[0].Type));
        Assert.Empty(none);
    }

    [Fact]
    public async Task When_the_one_call_fails_the_show_is_read_in_parts_and_so_are_the_next_for_a_while()
    {
        var tvmaze = WholeShow().On(u => u.AbsolutePath == "/shows/7" && Embedded(u), "{}", HttpStatusCode.BadGateway);
        var (provider, outage, time) = Provider(tvmaze);

        var show = await provider.GetShowAsync("7", Ct);

        Assert.Equal(("Harbour Lights", 2, 3, 2, "https://img.test/bg-main.jpg"),
            (show!.Title, show.Episodes.Count, show.Seasons.Count, show.Cast.Count, show.BackdropUrl));
        Assert.False(show.CastMissing || show.ImagesMissing);
        Assert.True(outage.IsActive);
        Assert.Equal(Now + TvMazeEmbedOutage.Duration, outage.Until);

        // The next show doesn't try the one call at all.
        tvmaze.Requests.Clear();
        await provider.GetShowAsync("7", Ct);
        Assert.DoesNotContain(tvmaze.Requests, r => r.Contains("embed", StringComparison.Ordinal));

        // After the outage's time it is tried again.
        time.Advance(TvMazeEmbedOutage.Duration + TimeSpan.FromSeconds(1));
        tvmaze.Requests.Clear();
        await provider.GetShowAsync("7", Ct);
        Assert.Contains(tvmaze.Requests, r => r.Contains("embed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task In_parts_a_show_is_read_without_cast_or_images_that_fail_and_says_so()
    {
        var tvmaze = WholeShow()
            .On("/shows/7/cast", "{}", HttpStatusCode.InternalServerError)
            .On("/shows/7/images", "{}", HttpStatusCode.BadGateway);
        var (provider, outage, _) = Provider(tvmaze);
        outage.Report();

        var show = await provider.GetShowAsync("7", Ct);

        Assert.Equal((2, 0, null), (show!.Episodes.Count, show.Cast.Count, show.BackdropUrl));
        Assert.True(show.CastMissing && show.ImagesMissing);
    }

    [Fact]
    public async Task In_parts_a_show_without_its_episodes_fails_and_an_unknown_one_is_nothing()
    {
        var (provider, outage, _) = Provider(WholeShow().On("/shows/7/episodes", "{}", HttpStatusCode.BadGateway));
        outage.Report();

        await Assert.ThrowsAsync<HttpRequestException>(() => provider.GetShowAsync("7", Ct));
        Assert.Null(await provider.GetShowAsync("999", Ct));
    }

    [Fact]
    public async Task A_makers_career_counts_their_shows_and_names_the_best_known()
    {
        var tvmaze = new FakeTvMaze().On("/people/20/crewcredits", """
            [
              { "type": "Creator", "_embedded": { "show": { "id": 7, "name": "Harbour Lights", "type": "Scripted", "status": "Ended", "premiered": "2024-03-01", "ended": "2025-06-01", "weight": 93, "rating": { "average": 8.1 }, "image": { "medium": "https://img.test/m.jpg" } } } },
              { "type": "Executive Producer", "_embedded": { "show": { "id": 7, "name": "Harbour Lights", "weight": 93 } } },
              { "type": "Developer", "_embedded": { "show": { "id": 7, "name": "Harbour Lights", "weight": 93 } } },
              { "type": "Executive Producer", "_embedded": { "show": { "id": 8, "name": "Low Tide", "weight": 99 } } },
              { "type": "Writer", "_embedded": { "show": { "id": 9, "name": "Written Only", "weight": 100 } } },
              { "type": "Creator", "_embedded": null }
            ]
            """);
        var (provider, _, _) = Provider(tvmaze);

        var career = await provider.GetCareerAsync("20", Ct);

        Assert.Equal((3, 1, 2), (career!.Shows, career.Created, career.ExecutiveProduced));
        // Only shows they made, most popular first; one they only wrote for isn't named.
        Assert.Equal(["Low Tide", "Harbour Lights"], career.NotableShows);
        var made = Assert.Single(career.Made!);
        Assert.Equal(("7", "Harbour Lights", "https://img.test/m.jpg", ShowStatus.Ended, 8.1, "scripted"),
            (made.ShowExternalId, made.Title, made.PosterUrl, made.Status, made.Rating, made.Kind));
        Assert.Equal(["Creator", "Developer"], made.Roles);
        Assert.Equal("/people/20/crewcredits?embed=show", tvmaze.Requests[0]);
    }

    [Fact]
    public async Task No_career_for_a_person_TVmaze_doesnt_have_or_who_made_nothing()
    {
        var (provider, _, _) = Provider(new FakeTvMaze().On("/people/21/crewcredits", "[]"));

        Assert.Null(await provider.GetCareerAsync("20", Ct));
        Assert.Null(await provider.GetCareerAsync("21", Ct));
    }

    [Fact]
    public async Task An_actors_roles_are_one_per_show_with_their_characters_joined()
    {
        var tvmaze = new FakeTvMaze().On("/people/1/castcredits", """
            [
              { "self": false, "voice": true, "_links": { "character": { "href": "https://api.tvmaze.com/characters/11", "name": "Mara" } },
                "_embedded": { "show": { "id": 7, "name": "Harbour Lights", "status": "Running", "premiered": "2024-03-01", "weight": 93, "rating": { "average": 8.1 }, "image": { "original": "https://img.test/o.jpg" } } } },
              { "self": false, "voice": false, "_links": { "character": { "name": "Mara's twin" } }, "_embedded": { "show": { "id": 7, "name": "Harbour Lights" } } },
              { "self": true, "voice": false, "_links": { "character": { "name": "Herself" } }, "_embedded": { "show": { "id": 8, "name": "A Chat Show" } } },
              { "self": false, "voice": true, "_links": null, "_embedded": { "show": { "id": 9 } } }
            ]
            """);
        var (provider, _, _) = Provider(tvmaze);

        var roles = await provider.GetCastCreditsAsync("1", Ct);

        Assert.Equal(new ProviderActingRole("7", "Harbour Lights", "https://img.test/o.jpg", ShowStatus.Airing, new DateOnly(2024, 3, 1), 93, 8.1, "Mara / Mara's twin", false), roles![0]);
        // Voice only when every credit in the show is; an appearance as themselves isn't a role.
        Assert.Equal(("9", "Show 9", null, true), (roles[1].ShowExternalId, roles[1].Title, roles[1].Character, roles[1].Voice));
        Assert.Equal(2, roles.Count);
        Assert.Null(await provider.GetCastCreditsAsync("404", Ct));
    }
}
