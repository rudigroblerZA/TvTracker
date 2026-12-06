using System.Net;
using System.Text.Json;
using Analytics.API.Apis;
using Analytics.Data;
using TvTracker.Tests;

namespace Analytics.IntegrationTests;

/// <summary>
/// The insights the worker computes and the API only reads, over HTTP: a show's document as stored, and the lists by
/// their window, genre, order and length. The rows are written here as the worker would leave them.
/// </summary>
public sealed class InsightListsApiTests(InsightListsApiTests.Lists lists) : IClassFixture<InsightListsApiTests.Lists>
{
    private static readonly Guid Lantern = Guid.NewGuid();
    private static readonly Guid Marrow = Guid.NewGuid();
    private static readonly Guid Nettle = Guid.NewGuid();
    private static readonly Guid Untagged = Guid.NewGuid();

    private readonly HttpClient member = lists.App.ClientFor(AnalyticsWorld.NewMember());

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// The app, with the computed rows in it.
    /// </summary>
    public sealed class Lists(PostgresServer server) : IAsyncLifetime
    {
        public AnalyticsApp App { get; } = new(server);

        public async ValueTask InitializeAsync()
        {
            await App.InitializeAsync();
            await using var db = App.Context();
            var computed = AnalyticsApp.Now.UtcDateTime;

            db.ShowInsights.Add(new ShowInsightsRow
            {
                ShowId = Lantern,
                Document = $$"""{"showId":"{{Lantern}}","title":"Lantern","trend":"improving","tags":[{"key":"slow-burn","label":"Slow burn","detail":"Gets better each season"}]}""",
                ComputedAtUtc = computed
            });
            db.ShowInsights.Add(new ShowInsightsRow { ShowId = Untagged, Document = $$"""{"showId":"{{Untagged}}","title":"Untagged"}""", ComputedAtUtc = computed });

            db.Premieres.AddRange(
                Premiere(Lantern, "Lantern", 3, AnalyticsApp.Now.AddDays(10), rating: 7.1, follows: 40),
                Premiere(Marrow, "Marrow", 2, AnalyticsApp.Now.AddDays(3), rating: 8.4, follows: 5),
                Premiere(Nettle, "Nettle", 1, AnalyticsApp.Now.AddDays(70), rating: 9.0, follows: 90),
                // Already out: yesterday's premiere isn't upcoming.
                Premiere(Untagged, "Untagged", 4, AnalyticsApp.Now.AddDays(-1), rating: 9.9, follows: 99));

            db.TopEpisodes.AddRange(
                Top("", 1, Marrow, "Marrow", "The Cut", 9.6, ours: 9.1, count: 12),
                Top("", 2, Lantern, "Lantern", "Wick", 9.4, ours: null, count: 0),
                Top("", 3, Nettle, "Nettle", "Sting", 9.2, ours: null, count: 0),
                Top("Crime", 1, Lantern, "Lantern", "Wick", 9.4, ours: null, count: 0));

            db.Discovery.AddRange(
                Gem("", 1, Marrow, "Marrow", 8.4),
                Gem("", 2, Lantern, "Lantern", 8.1),
                Gem("Crime", 1, Lantern, "Lantern", 8.1),
                new DiscoveryRow { List = DiscoveryLists.MostConsistent, Genre = "", Rank = 1, ShowId = Nettle, ShowTitle = "Nettle", Value = 0.2 });

            await db.SaveChangesAsync();
        }

        public ValueTask DisposeAsync() => App.DisposeAsync();

        private static PremiereRow Premiere(Guid showId, string title, int season, DateTimeOffset at, double rating, int follows) =>
            new() { ShowId = showId, ShowTitle = title, SeasonNumber = season, PremieresAtUtc = at, ShowExternalRating = rating, RecentFollows = follows, Genres = ["Crime"] };

        private static TopEpisodeRow Top(string genre, int rank, Guid showId, string show, string title, double rating, double? ours, int count) => new()
        {
            Genre = genre,
            Rank = rank,
            EpisodeId = Guid.NewGuid(),
            ShowId = showId,
            ShowTitle = show,
            SeasonNumber = 1,
            EpisodeNumber = rank,
            Title = title,
            ExternalRating = rating,
            OurRating = ours,
            OurRatingCount = count
        };

        private static DiscoveryRow Gem(string genre, int rank, Guid showId, string title, double value) =>
            new() { List = DiscoveryLists.HiddenGems, Genre = genre, Rank = rank, ShowId = showId, ShowTitle = title, ShowExternalRating = value, Value = value };
    }

    [Fact]
    public async Task A_shows_insights_are_the_stored_document_and_a_show_without_one_has_none()
    {
        using var response = await member.GetAsync($"/api/v1/shows/{Lantern}/insights", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal((Lantern, "Lantern", "improving", "slow-burn"), (
            document.RootElement.GetProperty("showId").GetGuid(),
            document.RootElement.GetProperty("title").GetString(),
            document.RootElement.GetProperty("trend").GetString(),
            document.RootElement.GetProperty("tags")[0].GetProperty("key").GetString()));
        Assert.Equal(HttpStatusCode.NotFound, await AnalyticsApp.StatusAsync(member, $"/api/v1/shows/{Marrow}/insights"));
    }

    [Fact]
    public async Task Tags_come_for_the_shows_asked_about_that_have_any()
    {
        var tags = await AnalyticsApp.GetAsync<Dictionary<Guid, List<ShowTag>>>(member,
            $"/api/v1/insights/tags?ids={Lantern},{Untagged},{Marrow},not-an-id");
        var none = await AnalyticsApp.GetAsync<Dictionary<Guid, List<ShowTag>>>(member, "/api/v1/insights/tags");

        // Untagged has a document without tags; Marrow has no document.
        var lantern = Assert.Single(tags);
        Assert.Equal(Lantern, lantern.Key);
        Assert.Equal([new ShowTag("slow-burn", "Slow burn", "Gets better each season")], lantern.Value);
        Assert.Empty(none);
    }

    [Fact]
    public async Task Tags_are_asked_for_a_hundred_shows_at_a_time_at_most()
    {
        var ids = string.Join(',', Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.BadRequest, await AnalyticsApp.StatusAsync(member, $"/api/v1/insights/tags?ids={ids}"));
    }

    [Fact]
    public async Task Premieres_are_the_upcoming_ones_in_the_window_soonest_first_or_as_sorted()
    {
        var byDate = await AnalyticsApp.GetAsync<List<PremiereDto>>(member, "/api/v1/insights/premieres");
        var byRating = await AnalyticsApp.GetAsync<List<PremiereDto>>(member, "/api/v1/insights/premieres?sort=rating");
        var anticipated = await AnalyticsApp.GetAsync<List<PremiereDto>>(member, "/api/v1/insights/premieres?sort=anticipated&days=90");
        var thisWeek = await AnalyticsApp.GetAsync<List<PremiereDto>>(member, "/api/v1/insights/premieres?days=7");
        var one = await AnalyticsApp.GetAsync<List<PremiereDto>>(member, "/api/v1/insights/premieres?limit=1");

        // Sixty days unless asked: Nettle's is in seventy. Yesterday's is never there.
        Assert.Equal(["Marrow", "Lantern"], byDate.Select(p => p.ShowTitle));
        Assert.Equal((Lantern, 3, AnalyticsApp.Now.AddDays(10), 7.1, 40), (byDate[1].ShowId, byDate[1].SeasonNumber, byDate[1].PremieresAtUtc, byDate[1].ShowExternalRating, byDate[1].RecentFollows));
        Assert.Equal(["Marrow", "Lantern"], byRating.Select(p => p.ShowTitle));
        Assert.Equal(["Nettle", "Lantern", "Marrow"], anticipated.Select(p => p.ShowTitle));
        Assert.Equal(["Marrow"], thisWeek.Select(p => p.ShowTitle));
        Assert.Equal(["Marrow"], one.Select(p => p.ShowTitle));
    }

    [Fact]
    public async Task Top_episodes_are_a_genres_list_by_rank()
    {
        var all = await AnalyticsApp.GetAsync<List<TopEpisodeDto>>(member, "/api/v1/insights/top-episodes");
        var crime = await AnalyticsApp.GetAsync<List<TopEpisodeDto>>(member, "/api/v1/insights/top-episodes?genre=Crime");
        var two = await AnalyticsApp.GetAsync<List<TopEpisodeDto>>(member, "/api/v1/insights/top-episodes?limit=2");
        var unknown = await AnalyticsApp.GetAsync<List<TopEpisodeDto>>(member, "/api/v1/insights/top-episodes?genre=Western");

        Assert.Equal(["The Cut", "Wick", "Sting"], all.Select(e => e.Title));
        Assert.Equal((Marrow, "Marrow", new RatingPair(9.6, 9.1, 12)), (all[0].ShowId, all[0].ShowTitle, all[0].Rating));
        Assert.Equal(["Wick"], crime.Select(e => e.Title));
        Assert.Equal(["The Cut", "Wick"], two.Select(e => e.Title));
        Assert.Empty(unknown);
    }

    [Fact]
    public async Task A_discovery_list_is_one_of_the_known_lists_by_rank_for_a_genre()
    {
        var gems = await AnalyticsApp.GetAsync<List<DiscoveryItemDto>>(member, $"/api/v1/insights/discover/{DiscoveryLists.HiddenGems}");
        var crime = await AnalyticsApp.GetAsync<List<DiscoveryItemDto>>(member, $"/api/v1/insights/discover/{DiscoveryLists.HiddenGems}?genre=Crime");
        var consistent = await AnalyticsApp.GetAsync<List<DiscoveryItemDto>>(member, $"/api/v1/insights/discover/{DiscoveryLists.MostConsistent}");

        Assert.Equal([(Marrow, "Marrow", 8.4), (Lantern, "Lantern", 8.1)], gems.Select(g => (g.ShowId, g.ShowTitle, g.Value)));
        Assert.Equal([Lantern], crime.Select(g => g.ShowId));
        Assert.Equal([(Nettle, 0.2)], consistent.Select(g => (g.ShowId, g.Value)));
        Assert.Equal(HttpStatusCode.NotFound, await AnalyticsApp.StatusAsync(member, "/api/v1/insights/discover/made-up"));
    }
}
