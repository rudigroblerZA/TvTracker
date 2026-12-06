using System.Net;
using System.Net.Http.Json;
using Catalog.API.Apis;
using Catalog.Data;
using Microsoft.EntityFrameworkCore;
using Pgvector;
using RabbitMQ.Client;
using TvTracker;
using TvTracker.EventBus.RabbitMQ;
using TvTracker.IntegrationEvents;

namespace Catalog.IntegrationTests;

/// <summary>
/// The ops dashboard's endpoints, asked over HTTP (<see cref="CatalogOpsApp"/>): who may see the admins' page and
/// figures, what the catalog says of itself, what becomes of another service's section when that service is down, and
/// the rules of the dead-letter replay. The catalog holds three shows: one airing, synced, due a refresh and indexed
/// for search; one ended whose index entry is older than its last sync; one upcoming with no genres, episodes or
/// entry. The tests that put dead letters on the broker each clear them away first.
/// </summary>
public sealed class CatalogOpsApiTests(CatalogOpsApp app) : IClassFixture<CatalogOpsApp>, IAsyncLifetime
{
    private const string Tracking = "tracking";

    private static readonly Guid Harbor = Guid.NewGuid(), NightShift = Guid.NewGuid(), Island = Guid.NewGuid();
    private static readonly Guid Ana = Guid.NewGuid(), Ben = Guid.NewGuid();
    private static readonly DateTime Today = CatalogOpsApp.Now.UtcDateTime;
    private static readonly string?[] TwoToTrackingAndOneFromNowhere = [Tracking, null, Tracking];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await using var db = app.Context();
        if (await db.Shows.AnyAsync(Ct))
        {
            return;
        }

        var ana = new Person { Id = Ana, Name = "Ana Ruiz", PhotoUrl = "https://img.example.test/ana.jpg", ExternalId = "p-1", CastCreditsRefreshedAtUtc = Today.AddDays(-2) };
        var ben = new Person { Id = Ben, Name = "Ben Okoye" };
        db.Shows.AddRange(
            new Show
            {
                Id = Harbor,
                Source = "test",
                ExternalId = "s-1",
                Title = "Harbor",
                Status = ShowStatus.Airing,
                Network = "NBC",
                PosterUrl = "https://img.example.test/harbor.jpg",
                Genres = ["Drama", "Crime"],
                Popularity = 90,
                CreatedAtUtc = Today.AddDays(-1),
                LastSyncedAtUtc = Today.AddHours(-2),
                NextRefreshAtUtc = Today.AddHours(-1),
                Seasons = [new Season { Id = Guid.NewGuid(), Number = 1, Name = "Season 1" }],
                Episodes =
                [
                    new Episode { Id = Guid.NewGuid(), ExternalId = "e-1", SeasonNumber = 1, EpisodeNumber = 1, Title = "New Docks", AirsAtUtc = new DateTimeOffset(2020, 1, 10, 20, 0, 0, TimeSpan.Zero), RuntimeMinutes = 45, ExternalRating = 8.1 },
                    new Episode { Id = Guid.NewGuid(), ExternalId = "e-2", SeasonNumber = 1, EpisodeNumber = 2, Title = "TBA", AirsAtUtc = new DateTimeOffset(2020, 1, 17, 20, 0, 0, TimeSpan.Zero) },
                    new Episode { Id = Guid.NewGuid(), ExternalId = "e-3", SeasonNumber = 1, EpisodeNumber = 3, Title = "Low Tide", AirsAtUtc = new DateTimeOffset(2040, 1, 24, 20, 0, 0, TimeSpan.Zero), RuntimeMinutes = 45 },
                ],
                Cast = [new CastMember { Person = ana, Character = "Det. Lena Cole" }, new CastMember { Person = ben, Character = "Captain Frank Dunn" }],
            },
            new Show
            {
                Id = NightShift,
                Source = "test",
                ExternalId = "s-2",
                Title = "Night Shift",
                Status = ShowStatus.Ended,
                Genres = ["Drama"],
                Popularity = 50,
                CreatedAtUtc = Today.AddDays(-3),
                LastSyncedAtUtc = Today.AddDays(-1),
                NextRefreshAtUtc = Today.AddDays(5),
                Cast = [new CastMember { Person = ana, Character = "Dr. Mara Voss" }],
            },
            new Show
            {
                Id = Island,
                Source = "test",
                ExternalId = "s-3",
                Title = "Island",
                Status = ShowStatus.Upcoming,
                CreatedAtUtc = Today.AddDays(-2),
                LastSyncedAtUtc = Today.AddDays(-2),
                NextRefreshAtUtc = Today.AddDays(1),
            });
        db.ShowEmbeddings.AddRange(
            Indexed(Harbor, Today.AddHours(-1)),
            Indexed(NightShift, Today.AddDays(-4)));
        await db.SaveChangesAsync(Ct);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // Who may ask

    [Theory]
    [InlineData("GET", "/api/v1/ops/stats")]
    [InlineData("GET", "/api/v1/ops/page")]
    [InlineData("POST", "/api/v1/ops/dead-letters/replay")]
    public async Task A_visitor_is_asked_to_sign_in(string method, string url)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);

        using var response = await app.Visitor.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("GET", "/api/v1/ops/stats", "some-member")]
    [InlineData("GET", "/api/v1/ops/stats", null)]
    [InlineData("GET", "/api/v1/ops/page", "some-member")]
    [InlineData("POST", "/api/v1/ops/dead-letters/replay", "some-member")]
    [InlineData("POST", "/api/v1/ops/dead-letters/replay", null)]
    public async Task A_member_who_is_no_admin_is_told_there_is_nothing_there(string method, string url, string? username)
    {
        using var client = app.Member(username);
        using var request = new HttpRequestMessage(new HttpMethod(method), url);

        using var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_member_who_is_no_admin_replays_nothing()
    {
        await ClearBrokerAsync();
        await DeadLettersAsync(Tracking);
        using var client = app.Member();

        using var response = await client.PostAsync("/api/v1/ops/dead-letters/replay", null, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal((1u, 0u), (await CountAsync(RabbitMQEventBus.DeadLetterQueue), await CountAsync(Tracking)));
    }

    // The figures

    [Fact]
    public async Task An_admin_gets_what_the_catalog_holds_whatever_the_case_of_their_username()
    {
        using var admin = app.Admin("Site-Admin");

        var stats = await CatalogOpsApp.GetAsync<OpsStats>(admin, "/api/v1/ops/stats");

        Assert.Equal(Today, stats.GeneratedAtUtc);
        var catalog = stats.Catalog;
        Assert.Equal(3, catalog.Shows);
        Assert.Equal(new Dictionary<string, int> { ["Airing"] = 1, ["Ended"] = 1, ["Upcoming"] = 1 }, catalog.ShowsByStatus);
        Assert.Equal((1, 3, 1), (catalog.Seasons, catalog.Episodes, catalog.UpcomingEpisodes));
        Assert.Equal((2, 1, 3), (catalog.People, catalog.PeopleWithDetails, catalog.CastCredits));
        Assert.Equal(1, catalog.ShowsDueForRefresh);
        Assert.Equal(Today.AddHours(-2), catalog.LastSyncedAtUtc);
        Assert.Equal([new OpsGenre("Drama", 2), new OpsGenre("Crime", 1)], catalog.TopGenres);
        Assert.Equal(
            [
                new OpsRecentShow(Harbor, "Harbor", "https://img.example.test/harbor.jpg", "NBC", "Airing", Today.AddDays(-1), Indexed: true),
                new OpsRecentShow(Island, "Island", null, null, "Upcoming", Today.AddDays(-2), Indexed: false),
                new OpsRecentShow(NightShift, "Night Shift", null, null, "Ended", Today.AddDays(-3), Indexed: true),
            ],
            catalog.RecentShows);
        Assert.Equal(0, catalog.Overrides?.Count);
        Assert.NotNull(catalog.Universes);
        Assert.NotNull(catalog.Wikimedia);
    }

    [Fact]
    public async Task The_figures_tell_a_current_index_entry_from_a_stale_one_and_a_missing_one()
    {
        using var admin = app.Admin();

        var stats = await CatalogOpsApp.GetAsync<OpsStats>(admin, "/api/v1/ops/stats");

        Assert.Equal(new SemanticIndexStats("test-model", Current: 1, Stale: 1, Missing: 1, Today.AddHours(-1)), stats.Catalog.SemanticIndex);
    }

    [Fact]
    public async Task The_figures_name_the_busiest_actors_with_their_shows_best_known_first_and_who_has_been_backfilled()
    {
        using var admin = app.Admin();

        var stats = await CatalogOpsApp.GetAsync<OpsStats>(admin, "/api/v1/ops/stats");

        Assert.Equal(2, stats.Catalog.TopActors.Count);
        var busiest = stats.Catalog.TopActors[0];
        Assert.Equal((Ana, "Ana Ruiz", "https://img.example.test/ana.jpg", 2), (busiest.Id, busiest.Name, busiest.PhotoUrl, busiest.Shows));
        Assert.Equal(["Harbor", "Night Shift"], busiest.ShowTitles);
        Assert.Equal((Ben, 1), (stats.Catalog.TopActors[1].Id, stats.Catalog.TopActors[1].Shows));
        // Only Ana has the provider's id, so only she can be backfilled, and she was two days ago.
        Assert.Equal(new OpsBackfills(Actors: 1, ActorsWithCredits: 1, ProviderCastCredits: 0, Today.AddDays(-2), ShowsWithCrew: 0, PeopleWithCareers: 0),
            stats.Catalog.Backfills);
    }

    [Fact]
    public async Task The_figures_count_what_is_wrong_with_the_data()
    {
        using var admin = app.Admin();

        var stats = await CatalogOpsApp.GetAsync<OpsStats>(admin, "/api/v1/ops/stats");

        // Two of Harbor's episodes have aired: one rated and timed, one a placeholder with neither.
        Assert.Equal(
            new OpsDataQuality(AiredEpisodes: 2, Rated: 1, WithoutRuntime: 1, PlaceholderTitles: 1, DuplicateNumbers: 0, SeasonsWithGaps: 0,
                ShowsWithoutGenres: 1, ShowsWithoutEpisodes: 2),
            stats.Catalog.DataQuality);
    }

    [Fact]
    public async Task The_figures_list_every_flag_and_whether_it_is_on()
    {
        using var admin = app.Admin();

        var stats = await CatalogOpsApp.GetAsync<OpsStats>(admin, "/api/v1/ops/stats");

        Assert.Contains(new OpsFlag(FeatureFlags.WeeklyDigest, On: true), stats.Catalog.Flags);
        Assert.Contains(new OpsFlag(FeatureFlags.Plans, On: true), stats.Catalog.Flags);
        Assert.All(stats.Catalog.Flags, flag => Assert.True(flag.On, flag.Key));
    }

    // The other services' sections

    [Fact]
    public async Task Each_other_services_section_is_what_that_service_answered()
    {
        var asked = new List<string>();
        HttpResponseMessage Answer(HttpRequestMessage request, object body)
        {
            lock (asked)
            {
                asked.Add($"{request.RequestUri!.Host}{request.RequestUri.AbsolutePath}");
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
        }
        app.Services["analytics"] = request => Answer(request, new { showsScored = 7 });
        app.Services["research"] = request => Answer(request, new { papers = 3 });
        app.Services["catalog-sync"] = request => Answer(request, request.RequestUri!.AbsolutePath.EndsWith("/tvmaze", StringComparison.Ordinal)
            ? new { imported = 12 }
            : new { state = "running" });
        using var admin = app.Admin();

        OpsStats stats;
        try
        {
            stats = await CatalogOpsApp.GetAsync<OpsStats>(admin, "/api/v1/ops/stats");
        }
        finally
        {
            app.Services.Clear();
        }

        Assert.Equal(7, stats.Analytics?.GetProperty("showsScored").GetInt32());
        Assert.Equal(3, stats.Research?.GetProperty("papers").GetInt32());
        Assert.Equal("running", stats.BulkImport?.GetProperty("state").GetString());
        Assert.Equal(12, stats.TvMaze?.GetProperty("imported").GetInt32());
        Assert.Equal(
            [
                "analytics.invalid/api/v1/ops/stats",
                "catalog-sync.invalid/api/v1/imports/bulk/current",
                "catalog-sync.invalid/api/v1/imports/tvmaze",
                "research.invalid/api/v1/ops/stats",
            ],
            asked.Order());
    }

    [Fact]
    public async Task A_service_that_is_down_fails_or_has_nothing_is_left_out_and_the_rest_is_still_there()
    {
        // Analytics can't be reached at all, Research fails, and the sync worker has no bulk import to speak of.
        app.Services["research"] = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);
        app.Services["catalog-sync"] = request => request.RequestUri!.AbsolutePath.EndsWith("/tvmaze", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { imported = 12 }) }
            : new HttpResponseMessage(HttpStatusCode.NotFound);
        using var admin = app.Admin();

        OpsStats stats;
        try
        {
            stats = await CatalogOpsApp.GetAsync<OpsStats>(admin, "/api/v1/ops/stats");
        }
        finally
        {
            app.Services.Clear();
        }

        Assert.Null(stats.Analytics);
        Assert.Null(stats.Research);
        Assert.Null(stats.BulkImport);
        Assert.Equal(12, stats.TvMaze?.GetProperty("imported").GetInt32());
        Assert.Equal(3, stats.Catalog.Shows);
    }

    [Fact]
    public async Task The_figures_count_the_dead_letters_and_none_before_anything_has_failed()
    {
        await ClearBrokerAsync();
        using var admin = app.Admin();

        var before = await CatalogOpsApp.GetAsync<OpsStats>(admin, "/api/v1/ops/stats");
        await DeadLettersAsync(Tracking, Tracking);
        var after = await CatalogOpsApp.GetAsync<OpsStats>(admin, "/api/v1/ops/stats");

        Assert.Equal(0u, before.DeadLetters);
        Assert.Equal(2u, after.DeadLetters);
    }

    // The page

    [Fact]
    public async Task An_admin_gets_the_page_with_the_apps_name_and_the_way_back_to_settings()
    {
        using var admin = app.Admin();

        using var response = await admin.GetAsync("/api/v1/ops/page", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        var html = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains("<title>Ops dashboard · TV Tracker</title>", html, StringComparison.Ordinal);
        Assert.Contains("href=\"settings#admin\"", html, StringComparison.Ordinal);
    }

    // Replaying dead letters

    [Fact]
    public async Task An_admins_replay_sends_each_dead_letter_back_to_the_queue_it_came_from_and_keeps_one_with_nowhere_to_go()
    {
        await ClearBrokerAsync();
        await DeadLettersAsync(TwoToTrackingAndOneFromNowhere);
        using var admin = app.Admin();

        using var response = await admin.PostAsync("/api/v1/ops/dead-letters/replay", null, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            new Dictionary<string, int> { [Tracking] = 2, [RabbitMQEventBus.KeptKey] = 1 },
            await response.Content.ReadFromJsonAsync<Dictionary<string, int>>(Ct));
        Assert.Equal((1u, 2u), (await CountAsync(RabbitMQEventBus.DeadLetterQueue), await CountAsync(Tracking)));
    }

    [Fact]
    public async Task A_replay_sends_back_no_more_than_asked_and_never_fewer_than_one()
    {
        await ClearBrokerAsync();
        await DeadLettersAsync(Tracking, Tracking, Tracking, Tracking);
        using var admin = app.Admin();

        var two = await ReplayAsync(admin, "/api/v1/ops/dead-letters/replay?max=2");
        var none = await ReplayAsync(admin, "/api/v1/ops/dead-letters/replay?max=0");
        var fewer = await ReplayAsync(admin, "/api/v1/ops/dead-letters/replay?max=-5");

        Assert.Equal(new Dictionary<string, int> { [Tracking] = 2 }, two);
        Assert.Equal(new Dictionary<string, int> { [Tracking] = 1 }, none);
        Assert.Equal(new Dictionary<string, int> { [Tracking] = 1 }, fewer);
        Assert.Equal((0u, 4u), (await CountAsync(RabbitMQEventBus.DeadLetterQueue), await CountAsync(Tracking)));
    }

    [Fact]
    public async Task A_replay_sends_back_five_hundred_at_most_however_many_are_asked_for()
    {
        await ClearBrokerAsync();
        await DeadLettersAsync([.. Enumerable.Repeat(Tracking, 502)]);
        using var admin = app.Admin();

        var asked = await ReplayAsync(admin, "/api/v1/ops/dead-letters/replay?max=9999");

        Assert.Equal(new Dictionary<string, int> { [Tracking] = 500 }, asked);
        Assert.Equal((2u, 500u), (await CountAsync(RabbitMQEventBus.DeadLetterQueue), await CountAsync(Tracking)));
    }

    [Fact]
    public async Task A_replay_with_no_dead_letters_or_before_anything_has_failed_answers_that_nothing_went_anywhere()
    {
        await ClearBrokerAsync();
        using var admin = app.Admin();

        var beforeAnyFailed = await ReplayAsync(admin, "/api/v1/ops/dead-letters/replay");
        await DeadLettersAsync();
        var empty = await ReplayAsync(admin, "/api/v1/ops/dead-letters/replay");

        Assert.Empty(beforeAnyFailed);
        Assert.Empty(empty);
    }

    [Fact]
    public async Task A_replay_address_whose_max_is_no_number_is_refused()
    {
        using var admin = app.Admin();

        using var response = await admin.PostAsync("/api/v1/ops/dead-letters/replay?max=lots", null, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // The unsigned page, which the service maps in Development only

    [Fact]
    public async Task The_developers_page_and_figures_need_no_sign_in_and_the_page_has_no_way_back_to_settings()
    {
        using var page = await app.Visitor.GetAsync("/ops", Ct);
        var stats = await CatalogOpsApp.GetAsync<OpsStats>(app.Visitor, "/ops/stats");

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
        var html = await page.Content.ReadAsStringAsync(Ct);
        Assert.Contains("<title>Ops dashboard · TV Tracker</title>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("settings#admin", html, StringComparison.Ordinal);
        Assert.Equal(3, stats.Catalog.Shows);
    }

    [Fact]
    public async Task The_developers_replay_is_refused_without_the_pages_header_and_replays_with_it()
    {
        await ClearBrokerAsync();
        await DeadLettersAsync(Tracking);
        using var wrong = new HttpRequestMessage(HttpMethod.Post, "/ops/dead-letters/replay") { Headers = { { "X-Ops-Action", "something-else" } } };
        using var right = new HttpRequestMessage(HttpMethod.Post, "/ops/dead-letters/replay") { Headers = { { "X-Ops-Action", "replay" } } };

        using var without = await app.Visitor.PostAsync("/ops/dead-letters/replay", null, Ct);
        using var withAnother = await app.Visitor.SendAsync(wrong, Ct);
        var untouched = await CountAsync(RabbitMQEventBus.DeadLetterQueue);
        using var with = await app.Visitor.SendAsync(right, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, without.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, withAnother.StatusCode);
        Assert.Equal(1u, untouched);
        Assert.Equal(HttpStatusCode.OK, with.StatusCode);
        Assert.Equal(new Dictionary<string, int> { [Tracking] = 1 }, await with.Content.ReadFromJsonAsync<Dictionary<string, int>>(Ct));
        Assert.Equal((0u, 1u), (await CountAsync(RabbitMQEventBus.DeadLetterQueue), await CountAsync(Tracking)));
    }

    private static async Task<Dictionary<string, int>> ReplayAsync(HttpClient client, string url)
    {
        using var response = await client.PostAsync(url, null, Ct);
        Assert.True(response.IsSuccessStatusCode, $"POST {url} answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return (await response.Content.ReadFromJsonAsync<Dictionary<string, int>>(Ct))!;
    }

    /// <summary>
    /// A broker on which nothing has failed yet: no dead letters, not even their queue, and no service's queue.
    /// </summary>
    private Task ClearBrokerAsync() => app.BrokerAsync(async channel =>
    {
        await channel.QueueDeleteAsync(RabbitMQEventBus.DeadLetterQueue, ifUnused: false, ifEmpty: false, cancellationToken: Ct);
        await channel.QueueDeleteAsync(Tracking, ifUnused: false, ifEmpty: false, cancellationToken: Ct);
    });

    /// <summary>
    /// The dead letters as services leave them, one for each queue named (null for a letter that doesn't say where it
    /// came from), and the Tracking service's queue for them to go back to.
    /// </summary>
    private Task DeadLettersAsync(params string?[] queues) => app.BrokerAsync(async channel =>
    {
        await channel.QueueDeclareAsync(RabbitMQEventBus.DeadLetterQueue, durable: true, exclusive: false, autoDelete: false, cancellationToken: Ct);
        await channel.QueueDeclareAsync(Tracking, durable: true, exclusive: false, autoDelete: false, cancellationToken: Ct);
        foreach (var queue in queues)
        {
            var properties = new BasicProperties { Type = "ShowAired", Headers = new Dictionary<string, object?>() };
            if (queue is not null)
            {
                properties.Headers[RabbitMQEventBus.QueueHeader] = queue;
            }
            await channel.BasicPublishAsync("", RabbitMQEventBus.DeadLetterQueue, mandatory: true, properties, "{\"title\":\"Friends\"}"u8.ToArray(), Ct);
        }
        // Until the broker has them all: a publish without confirms returns before the queue has the message.
        for (var i = 0; i < 100 && (await channel.QueueDeclarePassiveAsync(RabbitMQEventBus.DeadLetterQueue, Ct)).MessageCount < queues.Length; i++)
        {
            await Task.Delay(50, Ct);
        }
    });

    private Task<uint> CountAsync(string queue) => app.BrokerAsync(async channel =>
    {
        // A replayed letter is confirmed by the broker before the answer, and one sent back to the dead letters
        // (kept) is there again once the replay's channel has closed; give the count a moment to settle.
        var count = (await channel.QueueDeclarePassiveAsync(queue, Ct)).MessageCount;
        for (var i = 0; i < 10; i++)
        {
            await Task.Delay(50, Ct);
            var again = (await channel.QueueDeclarePassiveAsync(queue, Ct)).MessageCount;
            if (again == count)
            {
                break;
            }
            count = again;
        }
        return count;
    });

    private static ShowEmbedding Indexed(Guid showId, DateTime embeddedAtUtc)
    {
        var vector = new float[ShowEmbedding.Dimensions];
        vector[0] = 1;
        return new ShowEmbedding { ShowId = showId, Model = "test-model", Embedding = new Vector(vector), SourceHash = "test", EmbeddedAtUtc = embeddedAtUtc };
    }
}

/// <summary>
/// The ops figures with RabbitMQ down (<see cref="CatalogOpsAppWithoutBroker"/>), over an empty catalog.
/// </summary>
public sealed class CatalogOpsWithoutBrokerTests(CatalogOpsAppWithoutBroker app) : IClassFixture<CatalogOpsAppWithoutBroker>
{
    [Fact]
    public async Task With_the_broker_down_the_figures_are_still_there_without_the_dead_letters()
    {
        using var admin = app.Admin();

        var stats = await CatalogOpsApp.GetAsync<OpsStats>(admin, "/api/v1/ops/stats");

        Assert.Null(stats.DeadLetters);
        Assert.Equal(0, stats.Catalog.Shows);
        Assert.Empty(stats.Catalog.ShowsByStatus);
        Assert.Empty(stats.Catalog.RecentShows);
        Assert.Null(stats.Catalog.LastSyncedAtUtc);
        Assert.Equal(new SemanticIndexStats("test-model", 0, 0, 0, null), stats.Catalog.SemanticIndex);
    }

    [Fact]
    public async Task With_the_broker_down_a_replay_says_so_rather_than_fail()
    {
        var ct = TestContext.Current.CancellationToken;
        using var admin = app.Admin();
        using var fromThePage = new HttpRequestMessage(HttpMethod.Post, "/ops/dead-letters/replay") { Headers = { { "X-Ops-Action", "replay" } } };

        using var asAdmin = await admin.PostAsync("/api/v1/ops/dead-letters/replay", null, ct);
        using var inDevelopment = await app.Visitor.SendAsync(fromThePage, ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, asAdmin.StatusCode);
        Assert.Contains("The event broker can't be reached right now", await asAdmin.Content.ReadAsStringAsync(ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, inDevelopment.StatusCode);
    }
}
