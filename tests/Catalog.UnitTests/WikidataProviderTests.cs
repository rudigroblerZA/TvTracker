using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Catalog.SyncWorker.Providers;
using Catalog.SyncWorker.Providers.Wikidata;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using TvTracker.IntegrationEvents;

namespace Catalog.UnitTests;

/// <summary>
/// The Wikidata provider against canned answers: what it asks the query service, how it reads a show, its episodes and
/// its people from the rows, and what it does when Wikidata or Wikipedia has nothing or fails.
/// </summary>
public sealed class WikidataProviderTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 9, 12, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeTimeProvider time = new(Now);
    private readonly FakeWikimedia wikimedia;
    private readonly WikidataCatalogProvider provider;

    public WikidataProviderTests()
    {
        wikimedia = new FakeWikimedia(time);
        provider = new WikidataCatalogProvider(new WikidataSparql(wikimedia, time), time, NullLogger<WikidataCatalogProvider>.Instance);
    }

    public void Dispose()
    {
        wikimedia.Dispose();
    }

    /// <summary>
    /// The query service and Wikipedia, as far as these tests go: rows per kind of query (the last answer given wins,
    /// no rows for any other), a summary per article, and what was asked. Each request moves the clock on a second, so
    /// the client's spacing never holds the next one back.
    /// </summary>
    private sealed class FakeWikimedia(FakeTimeProvider time) : HttpMessageHandler, IHttpClientFactory
    {
        private readonly List<(Func<string, bool> Matches, HttpStatusCode Status, Dictionary<string, string>[] Rows)> answers = [];
        private readonly Dictionary<string, (HttpStatusCode Status, string Body)> articles = [];

        /// <summary>
        /// Every query sent, in order.
        /// </summary>
        public List<string> Queries { get; } = [];

        /// <summary>
        /// Every Wikipedia address asked for, in order.
        /// </summary>
        public List<string> Pages { get; } = [];

        public FakeWikimedia On(Func<string, bool> matches, params Dictionary<string, string>[] rows)
        {
            answers.Add((matches, HttpStatusCode.OK, rows));
            return this;
        }

        public FakeWikimedia Fails(Func<string, bool> matches, HttpStatusCode status)
        {
            answers.Add((matches, status, []));
            return this;
        }

        public FakeWikimedia Article(string title, string json, HttpStatusCode status = HttpStatusCode.OK)
        {
            articles[title] = (status, json);
            return this;
        }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (status, body) = (HttpStatusCode.OK, """{"results":{"bindings":[]}}""");
            if (request.Method == HttpMethod.Get)
            {
                Pages.Add(request.RequestUri!.AbsoluteUri);
                (status, body) = articles.GetValueOrDefault(request.RequestUri.AbsolutePath.Split('/')[^1], (HttpStatusCode.NotFound, "{}"));
            }
            else
            {
                var form = await request.Content!.ReadAsStringAsync(cancellationToken);
                var query = WebUtility.UrlDecode(form["query=".Length..]);
                Queries.Add(query);
                if (answers.LastOrDefault(a => a.Matches(query)) is { Matches: not null } answer)
                {
                    // A row about an item is given only when the query names that item or asks about no item by name,
                    // as the summaries of some shows are those shows' and no others.
                    var named = Regex.Matches(query, @"wd:(Q\d+)").Select(m => m.Groups[1].Value).Except(WikidataMapping.ShowTypes).ToHashSet();
                    var bindings = answer.Rows
                        .Where(r => !Summaries(query) || named.Contains(WikidataMapping.Id(r["item"])))
                        .Select(r => r.ToDictionary(v => v.Key, v => new { value = v.Value }));
                    (status, body) = (answer.Status, JsonSerializer.Serialize(new { results = new { bindings } }));
                }
            }
            time.Advance(TimeSpan.FromSeconds(1));
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    // The provider's kinds of query, told apart by something only each one says.
    private static bool Popular(string query) => query.Contains("FILTER(?sl >=", StringComparison.Ordinal);
    private static bool Search(string query) => query.Contains("EntitySearch", StringComparison.Ordinal);
    private static bool LookUp(string query) => query.Contains("LIMIT 1", StringComparison.Ordinal);
    private static bool Summaries(string query) => query.Contains("GROUP_CONCAT", StringComparison.Ordinal);
    private static bool Episodes(string query) => query.Contains("wd:Q21191270", StringComparison.Ordinal);
    private static bool People(string query) => query.Contains("\"cast\"", StringComparison.Ordinal);
    private static bool Career(string query) => query.Contains("?show ?prop", StringComparison.Ordinal);
    private static bool Credits(string query) => query.Contains("ps:P161 wd:", StringComparison.Ordinal);

    private const string Series = "http://www.wikidata.org/entity/Q5398426";
    private const string AnimatedSeries = "http://www.wikidata.org/entity/Q581714";

    private static string Wd(string id) => "http://www.wikidata.org/entity/" + id;

    private static string Day(int year, int month, int day) => $"{year:0000}-{month:00}-{day:00}T00:00:00Z";

    /// <summary>
    /// A result row: the variables Wikidata bound, each with its value as text.
    /// </summary>
    private static Dictionary<string, string> Row(params (string Variable, string? Value)[] values) =>
        values.Where(v => v.Value is not null).ToDictionary(v => v.Variable, v => v.Value!);

    /// <summary>
    /// What the summaries query says of one show.
    /// </summary>
    private static Dictionary<string, string> ShowRow(string id, string label, int sitelinks = 40, string? description = null,
        string? article = null, string? first = null, string? last = null, string? image = null, string? network = null,
        string? country = null, string? language = null, string types = Series, string? genres = null) =>
        Row(("item", Wd(id)), ("label", label), ("sl", sitelinks.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("description", description), ("article", article), ("first", first), ("last", last), ("img", image),
            ("network", network), ("country", country), ("language", language), ("types", types), ("genres", genres));

    private static Dictionary<string, string> EpisodeRow(string id, string? title, int? season, int? number, string? aired = null, string? minutes = null) =>
        Row(("ep", Wd(id)), ("title", title), ("season", season?.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("number", number?.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("aired", aired), ("minutes", minutes));

    private static Dictionary<string, string> PersonRow(string role, string id, string name, int sitelinks = 10, string? character = null,
        string? characterName = null, string? birth = null, string? death = null, string? gender = null, string? country = null, string? photo = null) =>
        Row(("role", role), ("person", Wd(id)), ("name", name), ("sl", sitelinks.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("char", character is null ? null : Wd(character)), ("charName", characterName), ("birth", birth), ("death", death),
            ("gender", gender), ("country", country), ("photo", photo));

    private FakeWikimedia BreakingBad() => wikimedia
        .On(Summaries, ShowRow("Q1079", "Breaking Bad", sitelinks: 40, description: "American crime drama television series",
            article: "https://en.wikipedia.org/wiki/Breaking_Bad", first: Day(2008, 1, 20), last: Day(2013, 9, 29),
            image: "http://commons.wikimedia.org/wiki/Special:FilePath/Breaking%20Bad%20logo.svg", network: "AMC", country: "US",
            language: "American English", genres: "drama television series|neo-Western|crime drama"))
        .On(Episodes,
            EpisodeRow("Q3", "Seven Thirty-Seven", 2, 1, Day(2009, 3, 8), "47.5"),
            EpisodeRow("Q2", "Cat's in the Bag...", 1, 2, Day(2008, 1, 27), "48"),
            EpisodeRow("Q1", "Pilot", 1, 1, Day(2008, 1, 20), "58"))
        .Article("Breaking_Bad", """{"title":"Breaking Bad","extract":"Breaking Bad is an American crime drama."}""");

    // --- Which shows -----------------------------------------------------------------------------------------------------

    [Fact]
    public void Its_shows_are_stored_as_wikidatas() => Assert.Equal("wikidata", provider.Name);

    [Fact]
    public async Task The_most_popular_shows_come_best_first_each_once_and_no_more_than_asked()
    {
        wikimedia.On(Popular,
            Row(("item", Wd("Q1079")), ("sl", "100")), Row(("item", Wd("Q1079")), ("sl", "100")),
            Row(("item", Wd("Q23572")), ("sl", "90")), Row(("item", Wd("Q886")), ("sl", "80")));
        var pages = new List<int>();

        var ids = await provider.GetPopularShowIdsAsync(2, pages.Add, Ct);

        Assert.Equal(["Q1079", "Q23572"], ids);
        // One query is the whole index.
        Assert.Equal([1], pages);
        var query = Assert.Single(wikimedia.Queries);
        // Twice as many as wanted are asked for, since a show of two types comes back twice.
        Assert.Contains("LIMIT 4", query);
        foreach (var type in WikidataMapping.ShowTypes)
        {
            Assert.Contains("wd:" + type, query);
        }
    }

    [Theory]
    [InlineData(100, 30)]
    [InlineData(200, 30)]
    [InlineData(201, 15)]
    [InlineData(1000, 15)]
    [InlineData(5000, 8)]
    public async Task The_more_shows_wanted_the_fewer_wikis_a_show_needs_a_page_on(int count, int floor)
    {
        await provider.GetPopularShowIdsAsync(count, cancellationToken: Ct);

        Assert.Contains($"FILTER(?sl >= {floor})", Assert.Single(wikimedia.Queries));
    }

    [Fact]
    public async Task The_featured_shows_are_the_hundred_most_popular_read_once_a_day()
    {
        wikimedia.On(Popular, Row(("item", Wd("Q1079")), ("sl", "100")));

        Assert.Equal(["Q1079"], await provider.GetFeaturedShowIdsAsync(Ct));
        time.Advance(TimeSpan.FromHours(23));
        Assert.Equal(["Q1079"], await provider.GetFeaturedShowIdsAsync(Ct));
        Assert.Contains("LIMIT 200", Assert.Single(wikimedia.Queries));

        // A day on, the list is read again.
        wikimedia.On(Popular, Row(("item", Wd("Q23572")), ("sl", "100")));
        time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(["Q23572"], await provider.GetFeaturedShowIdsAsync(Ct));
        Assert.Equal(2, wikimedia.Queries.Count);
    }

    [Fact]
    public async Task A_featured_list_that_couldnt_be_read_is_asked_for_again_next_time()
    {
        wikimedia.Fails(Popular, HttpStatusCode.InternalServerError);
        await Assert.ThrowsAsync<HttpRequestException>(() => provider.GetFeaturedShowIdsAsync(Ct));

        wikimedia.On(Popular, Row(("item", Wd("Q1079")), ("sl", "100")));

        Assert.Equal(["Q1079"], await provider.GetFeaturedShowIdsAsync(Ct));
    }

    [Fact]
    public async Task Wikidata_keeps_no_list_of_changed_shows_or_people()
    {
        Assert.Null(await provider.GetChangedShowsAsync(TimeSpan.FromDays(1), Ct));
        Assert.Null(await provider.GetChangedPeopleAsync(TimeSpan.FromDays(1), Ct));
        Assert.Empty(wikimedia.Queries);
    }

    // --- Search and lookups ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_search_gives_wikidatas_matches_in_its_order_each_once_up_to_the_limit()
    {
        wikimedia.On(Search,
            Row(("item", Wd("Q22908690")), ("ordinal", "0")), Row(("item", Wd("Q23831")), ("ordinal", "1")),
            Row(("item", Wd("Q22908690")), ("ordinal", "2")), Row(("item", Wd("Q1111")), ("ordinal", "3")));

        Assert.Equal(["Q22908690", "Q23831"], await provider.SearchShowIdsAsync("  The Office ", 2, Ct));

        // Trimmed, and only shows are asked for.
        var query = Assert.Single(wikimedia.Queries);
        Assert.Contains("mwapi:search \"The Office\";", query);
        Assert.Contains("wd:Q5398426", query);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_blank_search_asks_wikidata_nothing(string query)
    {
        Assert.Empty(await provider.SearchShowIdsAsync(query, 5, Ct));
        Assert.Empty(await provider.SearchShowsAsync(query, Ct));
        Assert.Empty(wikimedia.Queries);
    }

    [Fact]
    public async Task What_is_searched_for_cant_end_the_querys_text()
    {
        await provider.SearchShowIdsAsync("Say \"Yes\" \\ to\nthe Dress", 5, Ct);

        Assert.Contains("""mwapi:search "Say \"Yes\" \\ to the Dress";""", Assert.Single(wikimedia.Queries));
    }

    [Fact]
    public async Task Search_summaries_come_in_the_searchs_order_without_what_has_no_english_name()
    {
        wikimedia
            .On(Search, Row(("item", Wd("Q23831")), ("ordinal", "0")), Row(("item", Wd("Q999")), ("ordinal", "1")), Row(("item", Wd("Q22908690")), ("ordinal", "2")))
            // The summaries answer in an order of their own, and have nothing for Q999.
            .On(Summaries,
                ShowRow("Q22908690", "The Office", sitelinks: 20, first: Day(2001, 7, 9), last: Day(2003, 12, 27), network: "BBC Two", country: "GB",
                    language: "British English", genres: "mockumentary|sitcom", image: "http://commons.wikimedia.org/wiki/Special:FilePath/Office.png"),
                ShowRow("Q23831", "The Office", sitelinks: 80, first: Day(2005, 3, 24), network: "NBC", country: "US"));

        var shows = await provider.SearchShowsAsync("The Office", Ct);

        Assert.Equal(["Q23831", "Q22908690"], shows.Select(s => s.ExternalId));
        Assert.Equal(new ProviderShowSummary("Q22908690", "The Office", "https://commons.wikimedia.org/wiki/Special:FilePath/Office.png?width=340",
            new DateOnly(2001, 7, 9), new DateOnly(2003, 12, 27), "BBC Two", "GB", "British English", "scripted", 30, null), shows[1]);
        // Popularity is capped at TVmaze's 100.
        Assert.Equal(100, shows[0].Popularity);
    }

    [Fact]
    public async Task A_show_is_looked_up_by_its_tvdb_or_imdb_id()
    {
        wikimedia.On(LookUp, Row(("item", Wd("Q1079")), ("sl", "100")));

        Assert.Equal("Q1079", await provider.LookUpShowByTvdbAsync("81189", Ct));
        Assert.Equal("Q1079", await provider.LookUpShowByImdbAsync("tt0903747", Ct));

        Assert.Contains("wdt:P4835 \"81189\"", wikimedia.Queries[0]);
        Assert.Contains("wdt:P345 \"tt0903747\"", wikimedia.Queries[1]);
        // The best-known show with the id: a franchise's item can carry it too.
        Assert.All(wikimedia.Queries, q => Assert.Contains("ORDER BY DESC(?sl) LIMIT 1", q));
    }

    [Fact]
    public async Task An_id_no_show_has_looks_up_nothing()
    {
        Assert.Null(await provider.LookUpShowByTvdbAsync("0", Ct));
        Assert.Null(await provider.LookUpShowByImdbAsync("tt\"0", Ct));
        // The id is text in the query, whatever it holds.
        Assert.Contains("wdt:P345 \"tt\\\"0\"", wikimedia.Queries[1]);
    }

    // --- One show -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_show_reads_as_the_catalogs_fields()
    {
        BreakingBad();

        var show = await provider.GetShowAsync("Q1079", Ct);

        Assert.NotNull(show);
        Assert.Equal(("Q1079", "Breaking Bad", "AMC"), (show.ExternalId, show.Title, show.Network));
        // The overview is the Wikipedia article's lead.
        Assert.Equal("Breaking Bad is an American crime drama.", show.Overview);
        Assert.Equal(["https://en.wikipedia.org/api/rest_v1/page/summary/Breaking_Bad"], wikimedia.Pages);
        Assert.Equal("https://commons.wikimedia.org/wiki/Special:FilePath/Breaking%20Bad%20logo.svg?width=680", show.PosterUrl);
        Assert.Equal((new DateOnly(2008, 1, 20), ShowStatus.Ended), (show.FirstAirDate, show.Status));
        Assert.Equal(["Drama", "Crime", "Western"], show.Genres);
        Assert.Equal(["scripted", "english"], show.Keywords);
        Assert.Equal(60, show.Popularity);
        // What Wikidata doesn't have.
        Assert.Null(show.BackdropUrl);
        Assert.Null(show.Rating);
        Assert.Empty(show.WatchOptions);
        Assert.Empty(show.SimilarExternalIds);
        Assert.False(show.CastMissing);
    }

    [Fact]
    public async Task Its_episodes_come_in_order_and_its_seasons_are_the_ones_they_are_in()
    {
        BreakingBad();

        var show = await provider.GetShowAsync("Q1079", Ct);

        Assert.Equal([("Q1", 1, 1, "Pilot"), ("Q2", 1, 2, "Cat's in the Bag..."), ("Q3", 2, 1, "Seven Thirty-Seven")],
            show!.Episodes.Select(e => (e.ExternalId, e.SeasonNumber, e.EpisodeNumber, e.Title)));
        // The day it aired, from midnight UTC; a runtime of 47.5 minutes is 47.
        Assert.Equal((new DateTimeOffset(2009, 3, 8, 0, 0, 0, TimeSpan.Zero), 47), (show.Episodes[2].AirsAtUtc, show.Episodes[2].RuntimeMinutes));
        Assert.Equal(
            [new ProviderSeason(1, "Season 1", null, new DateTimeOffset(2008, 1, 20, 0, 0, 0, TimeSpan.Zero)),
             new ProviderSeason(2, "Season 2", null, new DateTimeOffset(2009, 3, 8, 0, 0, 0, TimeSpan.Zero))],
            show.Seasons);
    }

    [Fact]
    public async Task An_episode_wikidata_gives_twice_is_one_and_one_without_a_place_is_left_out()
    {
        wikimedia.On(Summaries, ShowRow("Q1079", "Breaking Bad"))
            .On(Episodes,
                // Two English labels give two rows for one episode.
                EpisodeRow("Q1", "Pilot", 1, 1, Day(2008, 1, 20)), EpisodeRow("Q1", "Breaking Bad (pilot)", 1, 1, Day(2008, 1, 20)),
                EpisodeRow("Q7", "A webisode", null, null, Day(2009, 2, 17)), EpisodeRow("Q8", "No number", 1, null),
                EpisodeRow("Q9", null, 1, 2));

        var show = await provider.GetShowAsync("Q1079", Ct);

        Assert.Equal([("Q1", "Pilot"), ("Q9", "Episode 2")], show!.Episodes.Select(e => (e.ExternalId, e.Title)));
        Assert.Equal([1], show.Seasons.Select(s => s.Number));
    }

    [Fact]
    public async Task A_show_with_no_episodes_on_wikidata_has_no_seasons()
    {
        wikimedia.On(Summaries, ShowRow("Q1079", "Breaking Bad", first: Day(2008, 1, 20)));

        var show = await provider.GetShowAsync("Q1079", Ct);

        Assert.Empty(show!.Seasons);
        Assert.Empty(show.Episodes);
        Assert.Equal(new DateOnly(2008, 1, 20), show.FirstAirDate);
    }

    [Fact]
    public async Task A_show_without_a_start_date_starts_with_its_first_dated_episode()
    {
        wikimedia.On(Summaries, ShowRow("Q1079", "Breaking Bad"))
            .On(Episodes, EpisodeRow("Q2", "Second", 1, 2, Day(2008, 1, 27)), EpisodeRow("Q1", "First", 1, 1, Day(2008, 1, 20)), EpisodeRow("Q3", "Undated", 2, 1));

        var show = await provider.GetShowAsync("Q1079", Ct);

        Assert.Equal((new DateOnly(2008, 1, 20), ShowStatus.Airing), (show!.FirstAirDate, show.Status));
    }

    [Fact]
    public async Task A_show_with_no_dates_at_all_is_upcoming()
    {
        wikimedia.On(Summaries, ShowRow("Q1079", "Breaking Bad")).On(Episodes, EpisodeRow("Q1", "First", 1, 1));

        var show = await provider.GetShowAsync("Q1079", Ct);

        Assert.Equal(((DateOnly?)null, ShowStatus.Upcoming), (show!.FirstAirDate, show.Status));
    }

    [Fact]
    public async Task A_show_that_starts_tomorrow_is_upcoming_and_one_that_ends_today_has_ended()
    {
        wikimedia.On(Summaries,
            ShowRow("Q1", "Tomorrow", first: Day(2026, 11, 10)),
            ShowRow("Q2", "Finale tonight", first: Day(2020, 1, 1), last: Day(2026, 11, 9)),
            ShowRow("Q3", "Ends next year", first: Day(2020, 1, 1), last: Day(2027, 5, 1)));

        Assert.Equal(ShowStatus.Upcoming, (await provider.GetShowAsync("Q1", Ct))!.Status);
        Assert.Equal(ShowStatus.Ended, (await provider.GetShowAsync("Q2", Ct))!.Status);
        Assert.Equal(ShowStatus.Airing, (await provider.GetShowAsync("Q3", Ct))!.Status);
    }

    [Fact]
    public async Task An_animated_series_is_animation_whatever_its_genres()
    {
        wikimedia.On(Summaries, ShowRow("Q1", "Bluey", types: Series + "|" + AnimatedSeries, genres: "children's television series", language: "Australian English"));

        var show = await provider.GetShowAsync("Q1", Ct);

        Assert.Equal(["animation", "english"], show!.Keywords);
        Assert.Equal(["Children"], show.Genres);
    }

    [Fact]
    public async Task A_show_with_no_language_has_only_its_kind_as_a_keyword()
    {
        wikimedia.On(Summaries, ShowRow("Q1", "Planet Earth", genres: "nature documentary"));

        Assert.Equal(["documentary"], (await provider.GetShowAsync("Q1", Ct))!.Keywords);
    }

    [Fact]
    public async Task Without_a_wikipedia_article_the_overview_is_wikidatas_description_as_a_sentence()
    {
        wikimedia.On(Summaries, ShowRow("Q1079", "Breaking Bad", description: "American crime drama television series"));

        var show = await provider.GetShowAsync("Q1079", Ct);

        Assert.Equal("American crime drama television series.", show!.Overview);
        Assert.Empty(wikimedia.Pages);
    }

    [Fact]
    public async Task A_description_that_is_a_sentence_already_gets_no_second_full_stop()
    {
        wikimedia.On(Summaries, ShowRow("Q1079", "Breaking Bad", description: "television series about a chemistry teacher."));

        Assert.Equal("Television series about a chemistry teacher.", (await provider.GetShowAsync("Q1079", Ct))!.Overview);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task When_wikipedia_has_no_summary_or_fails_the_description_stands_in(HttpStatusCode status)
    {
        wikimedia.On(Summaries, ShowRow("Q1079", "Breaking Bad", description: "american TV series", article: "https://en.wikipedia.org/wiki/Breaking_Bad"))
            .Article("Breaking_Bad", "{}", status);
        // A person is waiting, so a 429 isn't waited out.
        using var lane = ProviderCaller.Begin("history-import", ProviderLane.Interactive);

        var show = await provider.GetShowAsync("Q1079", Ct);

        Assert.Equal("American TV series.", show!.Overview);
    }

    [Fact]
    public async Task A_show_with_neither_article_nor_description_has_no_overview()
    {
        wikimedia.On(Summaries, ShowRow("Q1079", "Breaking Bad", article: "https://en.wikipedia.org/wiki/Breaking_Bad"))
            .Article("Breaking_Bad", """{"title":"Breaking Bad"}""");

        Assert.Null((await provider.GetShowAsync("Q1079", Ct))!.Overview);
    }

    [Fact]
    public async Task An_articles_title_goes_to_wikipedia_as_one_path_segment()
    {
        wikimedia.On(Summaries, ShowRow("Q1", "20/20", article: "https://en.wikipedia.org/wiki/20/20_(American_TV_program)"))
            .Article("20%2F20_%28American_TV_program%29", """{"extract":"20/20 is a newsmagazine."}""");

        var show = await provider.GetShowAsync("Q1", Ct);

        Assert.Equal("20/20 is a newsmagazine.", show!.Overview);
    }

    [Fact]
    public async Task An_item_that_isnt_a_show_is_no_show()
    {
        // The summaries query keeps to shows, so a film's id gets no row.
        Assert.Null(await provider.GetShowAsync("Q172241", Ct));
        // Nothing more is asked about it.
        Assert.Single(wikimedia.Queries);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1079")]
    [InlineData("q1079")]
    [InlineData("Q0")]
    [InlineData("Q1079 } UNION { ?item ?p ?o")]
    [InlineData("Q1079\n")]
    public async Task Something_that_isnt_an_item_id_never_reaches_a_query(string id)
    {
        Assert.Null(await provider.GetShowAsync(id, Ct));
        Assert.Null(await provider.GetCareerAsync(id, Ct));
        Assert.Null(await provider.GetCastCreditsAsync(id, Ct));
        Assert.Empty(wikimedia.Queries);
    }

    [Fact]
    public async Task A_very_long_title_or_network_is_cut_to_what_the_catalog_holds()
    {
        wikimedia.On(Summaries, ShowRow("Q1", new string('T', 300), network: new string('N', 300)));

        var show = await provider.GetShowAsync("Q1", Ct);

        Assert.Equal((256, 256), (show!.Title.Length, show.Network!.Length));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task A_show_wikidata_fails_part_of_isnt_given_half_read(HttpStatusCode status)
    {
        BreakingBad().Fails(Episodes, status);
        using var lane = ProviderCaller.Begin("search-import", ProviderLane.Interactive);

        // The sync loops skip a show on this and try it again later; a show without its episodes would lose them.
        var failed = await Assert.ThrowsAsync<HttpRequestException>(() => provider.GetShowAsync("Q1079", Ct));

        Assert.Equal(status, failed.StatusCode);
    }

    // --- A show's people ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_cast_is_those_with_a_character_first_then_the_best_known()
    {
        wikimedia.On(Summaries, ShowRow("Q1079", "Breaking Bad")).On(People,
            PersonRow("cast", "Q30", "John de Lancie", sitelinks: 90),
            PersonRow("cast", "Q20", "Aaron Paul", sitelinks: 70, character: "Q200", characterName: "Jesse Pinkman"),
            PersonRow("cast", "Q10", "Bryan Cranston", sitelinks: 80, character: "Q100", characterName: "Walter White"),
            PersonRow("cast", "Q41", "Guest B", sitelinks: 5),
            PersonRow("cast", "Q40", "Guest A", sitelinks: 5));

        var show = await provider.GetShowAsync("Q1079", Ct);

        Assert.Equal(["Bryan Cranston", "Aaron Paul", "John de Lancie", "Guest A", "Guest B"], show!.Cast.Select(c => c.Name));
        Assert.Equal(["Walter White", "Jesse Pinkman", null, null, null], show.Cast.Select(c => c.Character));
        Assert.Equal(["Q100"], show.Cast[0].CharacterExternalIds);
        Assert.Empty(show.Cast[2].CharacterExternalIds);
    }

    [Fact]
    public async Task An_actors_details_read_the_same_whatever_order_wikidata_answers_in()
    {
        const string photoA = "http://commons.wikimedia.org/wiki/Special:FilePath/A.jpg";
        const string photoB = "http://commons.wikimedia.org/wiki/Special:FilePath/B.jpg";
        wikimedia.On(Summaries, ShowRow("Q1", "Orphan Black")).On(People,
            // Two characters, two birth dates on record and two photos: a row for each combination Wikidata found.
            PersonRow("cast", "Q10", "Tatiana Maslany", character: "Q102", characterName: "Sarah Manning", birth: Day(1985, 9, 22),
                gender: Wd("Q6581072"), country: "Canada", photo: photoB),
            PersonRow("cast", "Q10", "Tatiana Maslany", character: "Q101", characterName: "Alison Hendrix", birth: Day(1985, 1, 1),
                gender: Wd("Q6581072"), country: "Canada", photo: photoA),
            PersonRow("cast", "Q10", "Tatiana Maslany", character: "Q101", characterName: "Alison Hendrix", birth: Day(1985, 9, 22),
                gender: Wd("Q6581072"), country: "Canada", photo: photoA));

        var actor = Assert.Single((await provider.GetShowAsync("Q1", Ct))!.Cast);

        Assert.Equal("Alison Hendrix / Sarah Manning", actor.Character);
        Assert.Equal(["Q101", "Q102"], actor.CharacterExternalIds);
        Assert.Equal("https://commons.wikimedia.org/wiki/Special:FilePath/A.jpg?width=300", actor.PhotoUrl);
        Assert.Equal(new ProviderPerson("Q10", new DateOnly(1985, 1, 1), null, "Female", "Canada"), actor.Person);
    }

    [Fact]
    public async Task A_character_with_no_english_name_is_kept_by_its_id()
    {
        wikimedia.On(Summaries, ShowRow("Q1", "Dark")).On(People, PersonRow("cast", "Q10", "Louis Hofmann", character: "Q100"));

        var actor = Assert.Single((await provider.GetShowAsync("Q1", Ct))!.Cast);

        Assert.Null(actor.Character);
        Assert.Equal(["Q100"], actor.CharacterExternalIds);
    }

    [Fact]
    public async Task The_cast_stops_at_twenty()
    {
        var people = Enumerable.Range(1, 25).Select(i => PersonRow("cast", $"Q{i}", $"Actor {i:00}", sitelinks: 100 - i, character: $"Q{1000 + i}")).ToArray();
        wikimedia.On(Summaries, ShowRow("Q9999", "Game of Thrones")).On(People, people);

        var show = await provider.GetShowAsync("Q9999", Ct);

        Assert.Equal(Enumerable.Range(1, 20).Select(i => $"Actor {i:00}"), show!.Cast.Select(c => c.Name));
    }

    [Fact]
    public async Task The_makers_are_creators_and_executive_producers_by_name_a_creator_first_in_their_roles()
    {
        wikimedia.On(Summaries, ShowRow("Q1079", "Breaking Bad")).On(People,
            PersonRow("Executive Producer", "Q51", "Vince Gilligan", photo: "http://commons.wikimedia.org/wiki/Special:FilePath/Vince.jpg"),
            PersonRow("Creator", "Q51", "Vince Gilligan", birth: Day(1967, 2, 10), gender: Wd("Q6581097"), country: "United States"),
            PersonRow("Executive Producer", "Q50", "Mark Johnson"),
            PersonRow("cast", "Q10", "Bryan Cranston", character: "Q100", characterName: "Walter White"),
            // He produced it too: he is in the cast and among the makers.
            PersonRow("Executive Producer", "Q10", "Bryan Cranston"));

        var show = await provider.GetShowAsync("Q1079", Ct);

        Assert.Equal(["Bryan Cranston", "Mark Johnson", "Vince Gilligan"], show!.Creatives!.Select(c => c.Name));
        var gilligan = show.Creatives![2];
        Assert.Equal(["Creator", "Executive Producer"], gilligan.Roles);
        Assert.Equal("https://commons.wikimedia.org/wiki/Special:FilePath/Vince.jpg?width=300", gilligan.PhotoUrl);
        Assert.Equal(new ProviderPerson("Q51", new DateOnly(1967, 2, 10), null, "Male", "United States"), gilligan.Person);
        Assert.Equal(["Executive Producer"], show.Creatives[0].Roles);
        Assert.Equal("Bryan Cranston", Assert.Single(show.Cast).Name);
    }

    [Fact]
    public async Task A_show_with_no_people_on_wikidata_has_an_empty_cast_and_no_makers()
    {
        wikimedia.On(Summaries, ShowRow("Q1079", "Breaking Bad"));

        var show = await provider.GetShowAsync("Q1079", Ct);

        Assert.Empty(show!.Cast);
        Assert.Empty(show.Creatives!);
    }

    // --- A person's work ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_career_counts_shows_by_role_names_the_best_known_and_lists_the_ones_created()
    {
        wikimedia
            .On(Career,
                Row(("show", Wd("Q1079")), ("role", "Creator")), Row(("show", Wd("Q1079")), ("role", "Executive Producer")),
                Row(("show", Wd("Q2")), ("role", "Executive Producer")), Row(("show", Wd("Q3")), ("role", "Creator")),
                // Wikidata has no English name for this one: counted, but it can't be listed.
                Row(("show", Wd("Q4")), ("role", "Creator")))
            .On(Summaries,
                ShowRow("Q3", "Better Call Saul", sitelinks: 50, first: Day(2015, 2, 8), last: Day(2022, 8, 15)),
                ShowRow("Q2", "Battle Creek", sitelinks: 10, first: Day(2015, 3, 1)),
                ShowRow("Q1079", "Breaking Bad", sitelinks: 100, first: Day(2008, 1, 20), last: Day(2013, 9, 29),
                    image: "http://commons.wikimedia.org/wiki/Special:FilePath/BB.svg"));

        var career = await provider.GetCareerAsync("Q4500", Ct);

        Assert.NotNull(career);
        Assert.Equal((4, 3, 2), (career.Shows, career.Created, career.ExecutiveProduced));
        Assert.Equal(["Breaking Bad", "Better Call Saul", "Battle Creek"], career.NotableShows);
        Assert.Equal(["Q3", "Q1079"], career.Made!.Select(m => m.ShowExternalId));
        var made = career.Made![1];
        Assert.Equal(("Breaking Bad", "https://commons.wikimedia.org/wiki/Special:FilePath/BB.svg?width=340", new DateOnly(2008, 1, 20), new DateOnly(2013, 9, 29)),
            (made.Title, made.PosterUrl, made.Premiered, made.Ended));
        Assert.Equal((ShowStatus.Ended, (double?)null, 100d, "scripted"), (made.Status, made.Rating, made.Popularity, made.Kind));
        // Only the part that makes it theirs: the show is in From the makers as one they created.
        Assert.Equal(["Creator"], made.Roles);
        Assert.Contains("?show ?prop wd:Q4500", wikimedia.Queries[0]);
    }

    [Fact]
    public async Task At_most_ten_shows_are_named_as_someones_best_known()
    {
        var shows = Enumerable.Range(1, 12).ToList();
        wikimedia.On(Career, shows.Select(i => Row(("show", Wd($"Q{i}")), ("role", "Executive Producer"))).ToArray())
            .On(Summaries, shows.Select(i => ShowRow($"Q{i}", $"Show {i:00}", sitelinks: i)).ToArray());

        var career = await provider.GetCareerAsync("Q4500", Ct);

        Assert.Equal(Enumerable.Range(3, 10).Reverse().Select(i => $"Show {i:00}"), career!.NotableShows);
        // An executive producer of everything created none of it.
        Assert.Empty(career.Made!);
    }

    [Fact]
    public async Task Someone_who_made_no_show_has_no_career()
    {
        Assert.Null(await provider.GetCareerAsync("Q4500", Ct));
        // Nothing to summarise, so nothing more is asked.
        Assert.Single(wikimedia.Queries);
    }

    [Fact]
    public async Task Shows_are_summarised_a_hundred_at_a_time()
    {
        var shows = Enumerable.Range(1, 150).ToList();
        wikimedia.On(Career, shows.Select(i => Row(("show", Wd($"Q{i}")), ("role", "Creator"))).ToArray());

        var career = await provider.GetCareerAsync("Q4500", Ct);

        Assert.Equal(150, career!.Shows);
        var summaries = wikimedia.Queries.Where(Summaries).ToList();
        Assert.Equal(2, summaries.Count);
        Assert.Contains("wd:Q100 }", summaries[0]);
        Assert.DoesNotContain("wd:Q101 ", summaries[0]);
        Assert.Contains("wd:Q101 ", summaries[1]);
    }

    [Fact]
    public async Task Acting_roles_are_the_shows_someone_is_in_with_who_they_play()
    {
        wikimedia
            .On(Credits,
                Row(("show", Wd("Q1079")), ("charName", "Walter White")),
                Row(("show", Wd("Q2")), ("charName", "Hal")), Row(("show", Wd("Q2")), ("charName", "Hal")), Row(("show", Wd("Q2")), ("charName", "Hal's twin")),
                Row(("show", Wd("Q3"))))
            .On(Summaries,
                ShowRow("Q1079", "Breaking Bad", sitelinks: 100, first: Day(2008, 1, 20), last: Day(2013, 9, 29), image: "http://commons.wikimedia.org/wiki/Special:FilePath/BB.svg"),
                ShowRow("Q2", "Malcolm in the Middle", sitelinks: 60, first: Day(2000, 1, 9), last: Day(2006, 5, 14)),
                ShowRow("Q3", "Family Guy", sitelinks: 20, first: Day(1999, 1, 31), types: AnimatedSeries));

        var roles = await provider.GetCastCreditsAsync("Q23547", Ct);

        Assert.NotNull(roles);
        var byShow = roles.ToDictionary(r => r.ShowExternalId);
        Assert.Equal(new ProviderActingRole("Q1079", "Breaking Bad", "https://commons.wikimedia.org/wiki/Special:FilePath/BB.svg?width=340",
            ShowStatus.Ended, new DateOnly(2008, 1, 20), 100, null, "Walter White", false), byShow["Q1079"]);
        Assert.Equal("Hal / Hal's twin", byShow["Q2"].Character);
        // A part in an animated series is a voice; the character isn't named, and the show still airs.
        Assert.Equal(((string?)null, true, ShowStatus.Airing), (byShow["Q3"].Character, byShow["Q3"].Voice, byShow["Q3"].Status));
        Assert.Contains("ps:P161 wd:Q23547", wikimedia.Queries[0]);
    }

    [Fact]
    public async Task Someone_in_no_show_has_no_acting_roles()
    {
        Assert.Empty((await provider.GetCastCreditsAsync("Q23547", Ct))!);
        Assert.Single(wikimedia.Queries);
    }
}
