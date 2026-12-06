using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using OpenFeature;
using OpenFeature.Hosting.Providers.Memory;
using OpenFeature.Providers.Memory;
using Research.API.Apis;
using Research.API.Services;
using Research.Data;
using TvTracker;
using TvTracker.Persistence;
using TvTracker.Tests;

[assembly: AssemblyFixture(typeof(PostgresServer))]

namespace Research.IntegrationTests;

/// <summary>
/// Research.API's endpoints on an in-memory server, for one test class: the routes as the service maps them, with
/// their flag gates and sign-in rules, the draft queue running, over a real database of the class's own. What stands
/// in for the rest of the service's surroundings:
/// <list type="bullet">
/// <item><b>Flags:</b> every flag is on, but those in <see cref="Off"/>.</item>
/// <item><b>Sign-in:</b> a request with the test headers is that member's. <see cref="Moderator"/> is the one user the
/// configuration names as a moderator; anyone else is a member who isn't.</item>
/// <item><b>The clock:</b> <see cref="Time"/>, which starts at <see cref="Now"/>.</item>
/// <item><b>The event bus:</b> <see cref="Bus"/>, a list.</item>
/// <item><b>Every other system</b> (<see cref="Http"/>, which also records what was asked): Catalog answers with the
/// shows in <see cref="Shows"/>; the sync worker with <see cref="SyncWorker"/> (it accepts every override until told
/// otherwise); Wikidata and Wikipedia with <see cref="Wikidata"/> and <see cref="Wikipedia"/> (they know nothing
/// until told); the model server has the model and answers a draft with <see cref="Model"/>; any other host is a web
/// page's, answered by <see cref="Pages"/>. TMDB has no key, as in a deployment without one.</item>
/// </list>
/// </summary>
public sealed class ResearchApp(PostgresServer server) : IAsyncLifetime
{
    public static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// The model the service is configured to draft with.
    /// </summary>
    public const string ModelName = "test/model";

    private const string ModelHost = "model-runner.test";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private string connectionString = "";
    private WebApplication? app;

    public FakeTimeProvider Time { get; } = new(Now);

    public RecordingEventBus Bus { get; } = new();

    /// <summary>
    /// Flags that are off for everyone. Set before the first request that asks about the flag: answers are kept a few
    /// seconds.
    /// </summary>
    public HashSet<string> Off { get; } = [];

    /// <summary>
    /// The shows Catalog has.
    /// </summary>
    public ConcurrentDictionary<Guid, CatalogShow> Shows { get; } = new();

    /// <summary>
    /// The episodes Catalog has, by id.
    /// </summary>
    public ConcurrentDictionary<Guid, CatalogEpisode> Episodes { get; } = new();

    /// <summary>
    /// Catalog's most popular shows, most popular first; none, as it starts.
    /// </summary>
    public List<CatalogShowFacts> Popular { get; set; } = [];

    /// <summary>
    /// What the catalog sync worker answers an override with; null, as it starts, accepts it.
    /// </summary>
    public Func<StandInHttp.Asked, HttpResponseMessage>? SyncWorker { get; set; }

    /// <summary>
    /// What Wikidata's query service answers; null, as it starts, is no item for the show.
    /// </summary>
    public Func<StandInHttp.Asked, HttpResponseMessage>? Wikidata { get; set; }

    /// <summary>
    /// What Wikipedia answers; null, as it starts, is no such article.
    /// </summary>
    public Func<StandInHttp.Asked, HttpResponseMessage>? Wikipedia { get; set; }

    /// <summary>
    /// What the model writes when asked for a draft; null, as it starts, is a sentence citing source 1.
    /// </summary>
    public Func<StandInHttp.Asked, HttpResponseMessage>? Model { get; set; }

    /// <summary>
    /// What a web page's host answers; null, as it starts, is no such page.
    /// </summary>
    public Func<StandInHttp.Asked, HttpResponseMessage>? Pages { get; set; }

    /// <summary>
    /// Every other system, as one client factory; its <see cref="StandInHttp.Requests"/> are what the service asked.
    /// </summary>
    public StandInHttp Http { get; private set; } = null!;

    /// <summary>
    /// A visitor's client.
    /// </summary>
    public HttpClient Visitor { get; private set; } = null!;

    /// <summary>
    /// The moderator's client: "Mo Derator", whose username the configuration lists.
    /// </summary>
    public HttpClient Moderator { get; private set; } = null!;

    public const string ModeratorId = "moderator-1";
    public const string ModeratorName = "Mo Derator";

    public async ValueTask InitializeAsync()
    {
        connectionString = await server.CreateDatabaseAsync();
        await using (var db = Context())
        {
            await db.Database.MigrateAsync();
        }
        Http = new StandInHttp(Answer);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration["Moderation:Users:0"] = "mo";
        builder.Configuration["Research:ChatEndpoint"] = $"https://{ModelHost}/engines/v1";
        builder.Configuration["Research:ChatModel"] = ModelName;

        builder.Services.AddDbContext<ResearchContext>(options => options.UseNpgsql(connectionString));
        builder.Services.AddMemoryCache();
        builder.Services.AddSingleton<TimeProvider>(Time);
        builder.Services.AddSingleton<TvTracker.EventBus.IEventBus>(Bus);
        // The outbox alone, without the jobs that send it on and clear it out.
        builder.Services.AddScoped<IIntegrationEventOutbox, IntegrationEventOutbox<ResearchContext>>();

        builder.Services.AddOpenFeature(openFeature => openFeature.AddInMemoryProvider(_ => Flags()));
        builder.Services.AddScoped<CachedFlags>();

        builder.Services.AddTestSignIn();
        builder.Services.AddAuthorizationBuilder().AddPolicy(AuthenticationExtensions.InternalPolicy, policy => policy
            .RequireAuthenticatedUser()
            .RequireAssertion(context => AuthenticationExtensions.IsInternalCaller(context.User, [IdentitySettings.InternalClient])));

        // Every client the service makes, by name or typed, is the stand-in's.
        builder.Services.AddSingleton<IHttpClientFactory>(Http);
        builder.Services.AddSingleton(new CatalogReader(Http.CreateClient("catalog-api")));
        builder.Services.AddSingleton(services => new CatalogOverrides(Http.CreateClient("catalog-sync"), services.GetRequiredService<ILogger<CatalogOverrides>>()));
        builder.Services.AddSingleton<Researchers>();
        builder.Services.AddSingleton<InsightDrafter>();
        builder.Services.AddSingleton<DraftQueue>();
        builder.Services.AddHostedService(services => services.GetRequiredService<DraftQueue>());
        // There for its endpoint to ask; its own rounds aren't started.
        builder.Services.AddSingleton<ResearchAssistant>();
        builder.Services.AddSingleton<WebPageSource>();
        builder.Services.AddSingleton<WikimediaSource>();
        builder.Services.AddSingleton<TmdbSource>();
        builder.Services.AddProblemDetails();

        app = builder.Build();
        app.MapOpsApi();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapResearchApi();
        app.MapEpisodeNotesApi();
        app.MapResearchQueueApi();
        app.MapAwardsApi();
        app.MapExportApi();
        await app.StartAsync();
        Visitor = app.GetTestClient();
        Moderator = ClientFor(ModeratorId, ModeratorName, "mo");
    }

    public async ValueTask DisposeAsync()
    {
        Visitor?.Dispose();
        Moderator?.Dispose();
        if (app is not null)
        {
            await app.DisposeAsync();
        }
    }

    /// <summary>
    /// A context of its own, for a test to fill the database with or read it back.
    /// </summary>
    public ResearchContext Context() => new(new DbContextOptionsBuilder<ResearchContext>().UseNpgsql(connectionString).Options);

    /// <summary>
    /// A client whose requests are the member's; one who isn't a moderator unless their username is the moderator's.
    /// </summary>
    public HttpClient ClientFor(string userId, string? name = null, string? username = null) =>
        app!.GetTestClient().SignedInAs(userId, name, username ?? userId);

    /// <summary>
    /// Puts a show in the catalog and answers with it: from TVmaze, three seasons, on Channel 9 since 2020.
    /// </summary>
    public CatalogShow AddShow(string title, string? externalId = "4242")
    {
        var show = new CatalogShow(Guid.NewGuid(), title, $"{title} is a drama about a port town.", new DateOnly(2020, 3, 1), "Channel 9",
            [new CatalogSeason(1, 8), new CatalogSeason(2, 8), new CatalogSeason(3, 6)],
            [new CatalogCreative(Guid.NewGuid(), "Ada Wren", ["Creator"])], "tvmaze", externalId);
        Shows[show.Id] = show;
        return show;
    }

    /// <summary>
    /// Puts an episode of the show in the catalog and answers with it.
    /// </summary>
    public CatalogEpisode AddEpisode(CatalogShow show, int season, int number)
    {
        var episode = new CatalogEpisode(Guid.NewGuid(), show.Id, season, number, $"Episode {number}");
        Episodes[episode.Id] = episode;
        return episode;
    }

    /// <summary>
    /// What a GET answers, read as <typeparamref name="T"/>; fails the test unless the answer is a success.
    /// </summary>
    public static async Task<T> GetAsync<T>(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url, TestContext.Current.CancellationToken);
        return await ReadAsync<T>(response);
    }

    /// <summary>
    /// A successful answer's body, read as <typeparamref name="T"/>; fails the test if it isn't one.
    /// </summary>
    public static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode,
            $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri} answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        return (await response.Content.ReadFromJsonAsync<T>(TestContext.Current.CancellationToken))!;
    }

    /// <summary>
    /// The first message under a field of a validation problem.
    /// </summary>
    public static async Task<string?> ErrorAsync(HttpResponseMessage response, string field)
    {
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return problem.RootElement.TryGetProperty("errors", out var errors) && errors.TryGetProperty(field, out var messages) ? messages[0].GetString() : null;
    }

    /// <summary>
    /// What the model server answers when the model wrote <paramref name="content"/>.
    /// </summary>
    public static HttpResponseMessage Wrote(string content) =>
        StandInHttp.Json(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } }));

    private Dictionary<string, Flag> Flags()
    {
        var flags = TestApi.AllFlagsOn();
        var variants = new Dictionary<string, bool> { ["on"] = true, ["off"] = false };
        foreach (var flag in flags.Keys.ToList())
        {
            flags[flag] = new Flag<bool>(variants, "on", _ => Off.Contains(flag) ? "off" : "on");
        }
        return flags;
    }

    private HttpResponseMessage Answer(StandInHttp.Asked asked) => asked.Url.Host switch
    {
        "catalog-api.test" when asked.Url.AbsolutePath == "/api/v1/shows/facts" => StandInHttp.Json(JsonSerializer.Serialize(Popular, Web)),
        "catalog-api.test" when asked.Url.AbsolutePath.StartsWith("/api/v1/episodes/", StringComparison.Ordinal) =>
            Guid.TryParse(asked.Url.Segments[^1], out var episodeId) && Episodes.TryGetValue(episodeId, out var episode)
                ? StandInHttp.Json(JsonSerializer.Serialize(episode, Web))
                : new HttpResponseMessage(HttpStatusCode.NotFound),
        "catalog-api.test" => Guid.TryParse(asked.Url.Segments[^1], out var id) && asked.Url.AbsolutePath.StartsWith("/api/v1/shows/", StringComparison.Ordinal)
            && Shows.TryGetValue(id, out var show)
                ? StandInHttp.Json(JsonSerializer.Serialize(show, Web))
                : new HttpResponseMessage(HttpStatusCode.NotFound),
        "catalog-sync.test" => SyncWorker?.Invoke(asked) ?? new HttpResponseMessage(asked.Method == HttpMethod.Delete ? HttpStatusCode.NoContent : HttpStatusCode.OK),
        "query.wikidata.org" => Wikidata?.Invoke(asked) ?? StandInHttp.Json("""{"results":{"bindings":[]}}"""),
        "en.wikipedia.org" => Wikipedia?.Invoke(asked) ?? new HttpResponseMessage(HttpStatusCode.NotFound),
        ModelHost => asked.Method == HttpMethod.Get
            ? new HttpResponseMessage(HttpStatusCode.OK)
            : Model?.Invoke(asked) ?? Wrote("A drama about a port town [1]."),
        _ => Pages?.Invoke(asked) ?? new HttpResponseMessage(HttpStatusCode.NotFound)
    };
}
