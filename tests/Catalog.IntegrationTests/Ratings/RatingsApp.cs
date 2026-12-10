using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using OpenFeature;
using OpenFeature.Hosting.Providers.Memory;
using Catalog.API.Apis;
using Catalog.API.Services;
using Catalog.Data;
using TvTracker;
using TvTracker.Persistence;
using TvTracker.Tests;

namespace Catalog.IntegrationTests;

/// <summary>
/// Catalog.API's rating, comment, community and moderation endpoints on an in-memory server, for one test class: the
/// routes as the service maps them, with their sign-in rules and flag gates, over a real database of the class's own. What stands in for the rest
/// of the service's surroundings:
/// <list type="bullet">
/// <item><b>Sign-in:</b> <see cref="TestSignIn"/>: a request is the member's its header names. The member whose
/// sign-in name is <see cref="ModeratorName"/> is a moderator.</item>
/// <item><b>Flags:</b> every flag is on.</item>
/// <item><b>The clock:</b> <see cref="Time"/>, which starts at <see cref="Now"/>.</item>
/// <item><b>The event bus:</b> <see cref="Bus"/>, a list.</item>
/// <item><b>The catalog:</b> what a test puts in it (<see cref="CastAsync"/>).</item>
/// <item><b>The catalog sync worker:</b> answers <see cref="SyncAnswers"/> and keeps what it was sent in
/// <see cref="SyncRequests"/>.</item>
/// <item><b>GIFs:</b> off, as they are without a GIPHY key.</item>
/// </list>
/// </summary>
public sealed class RatingsApp(PostgresServer server) : IAsyncLifetime
{
    public static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// The sign-in name the service is configured to take for a moderator's.
    /// </summary>
    public const string ModeratorName = "the-moderator";

    /// <summary>
    /// A word the service is configured to refuse in posts.
    /// </summary>
    public const string BlockedTerm = "zxqvblocked";

    private string connectionString = "";
    private WebApplication? app;

    public FakeTimeProvider Time { get; } = new(Now);

    public RecordingEventBus Bus { get; } = new();

    /// <summary>
    /// What the sync worker answers when asked to apply a correction, by the correction's show; 200 for a show not named.
    /// </summary>
    public ConcurrentDictionary<Guid, HttpStatusCode> SyncAnswers { get; } = new();

    /// <summary>
    /// What the sync worker was sent: the method, the path and the body.
    /// </summary>
    public ConcurrentQueue<(HttpMethod Method, string Path, string Body)> SyncRequests { get; } = new();

    /// <summary>
    /// A visitor's client.
    /// </summary>
    public HttpClient Visitor { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        connectionString = await server.CreateDatabaseAsync();
        await using (var db = Context())
        {
            await db.Database.MigrateAsync();
        }

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration["Moderation:Users:0"] = ModeratorName;
        builder.Configuration["Moderation:BlockedTerms:0"] = BlockedTerm;

        builder.Services.AddDbContext<CatalogContext>(options => options.UseNpgsql(connectionString, npgsql => npgsql.UseVector()));
        builder.Services.AddHybridCache();
        builder.Services.AddSingleton<TimeProvider>(Time);
        builder.Services.AddSingleton<TvTracker.EventBus.IEventBus>(Bus);
        // The outbox alone, without the jobs that send it on and clear it out.
        builder.Services.AddScoped<IIntegrationEventOutbox, IntegrationEventOutbox<CatalogContext>>();

        builder.Services.AddOpenFeature(openFeature => openFeature.AddInMemoryProvider(_ => TestApi.AllFlagsOn()));
        builder.Services.AddScoped<CachedFlags>();
        builder.Services.AddTestSignIn();

        builder.Services.AddSingleton<Moderation>();
        builder.Services.Configure<GiphyOptions>(builder.Configuration.GetSection("Giphy"));
        builder.Services.AddHttpClient<CatalogSyncClient>(http => http.BaseAddress = new Uri("http://catalog-sync/"))
            .ConfigurePrimaryHttpMessageHandler(() => new Answering(AsSyncWorkerAsync));
        builder.Services.AddProblemDetails();

        app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapRatingsApi();
        app.MapCommentsApi();
        app.MapCommunityApi();
        app.MapModerationApi();
        app.MapDuelsApi();
        app.MapCharacterVotesApi();
        app.MapExportApi();
        await app.StartAsync();
        Visitor = app.GetTestClient();
    }

    public async ValueTask DisposeAsync()
    {
        Visitor?.Dispose();
        if (app is not null)
        {
            await app.DisposeAsync();
        }
    }

    /// <summary>
    /// A context of its own, for a test to fill the database with or read it back.
    /// </summary>
    public CatalogContext Context() => new(new DbContextOptionsBuilder<CatalogContext>().UseNpgsql(connectionString, npgsql => npgsql.UseVector()).Options);

    /// <summary>
    /// A client whose requests are the member's.
    /// </summary>
    public HttpClient ClientFor(string userId, string? name = null, string? username = null) =>
        app!.GetTestClient().SignedInAs(userId, name, username);

    /// <summary>
    /// A moderator's client.
    /// </summary>
    public HttpClient Moderator(string userId) => ClientFor(userId, "Mo Derator", ModeratorName);

    /// <summary>
    /// Records that the member has watched the episodes of the show.
    /// </summary>
    public async Task WatchedAsync(string userId, Guid showId, params Guid[] episodeIds)
    {
        await using var db = Context();
        db.WatchedEpisodes.AddRange(episodeIds.Select(id => new WatchedEpisode
        {
            UserId = userId,
            EpisodeId = id,
            ShowId = showId,
            WatchedAtUtc = Time.GetUtcNow().UtcDateTime
        }));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Puts the show in the catalog with these people as its cast.
    /// </summary>
    public async Task CastAsync(Guid showId, params Guid[] people)
    {
        await using var db = Context();
        db.Shows.Add(new Show { Id = showId, Source = "test", ExternalId = showId.ToString("N"), Title = $"Show {showId:N}" });
        foreach (var person in people)
        {
            db.People.Add(new Person { Id = person, Name = $"Person {person:N}" });
            db.Cast.Add(new CastMember { ShowId = showId, PersonId = person });
        }
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// What a GET answers the client, read as <typeparamref name="T"/>; fails the test unless the answer is a success.
    /// </summary>
    public static async Task<T> GetAsync<T>(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url, TestContext.Current.CancellationToken);
        return await ReadAsync<T>(response, $"GET {url}");
    }

    /// <summary>
    /// The answer's body read as <typeparamref name="T"/>; fails the test unless the answer is a success.
    /// </summary>
    public static async Task<T> ReadAsync<T>(HttpResponseMessage response, string what = "The request")
    {
        Assert.True(response.IsSuccessStatusCode, $"{what} answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        return (await response.Content.ReadFromJsonAsync<T>(TestContext.Current.CancellationToken))!;
    }

    /// <summary>
    /// Fails the test unless the answer is a 400 that names the field, with the message when one is given.
    /// </summary>
    public static async Task AssertRefusedAsync(HttpResponseMessage response, string field, string? message = null)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(TestContext.Current.CancellationToken);
        Assert.True(problem.GetProperty("errors").TryGetProperty(field, out var errors), $"No error for {field} in {problem}");
        if (message is not null)
        {
            Assert.Equal(message, errors[0].GetString());
        }
    }

    private async Task<HttpResponseMessage> AsSyncWorkerAsync(HttpRequestMessage request)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync();
        SyncRequests.Enqueue((request.Method, request.RequestUri!.AbsolutePath, body));
        var status = SyncAnswers.Where(answer => body.Contains(answer.Key.ToString(), StringComparison.OrdinalIgnoreCase))
            .Select(answer => (HttpStatusCode?)answer.Value).FirstOrDefault() ?? HttpStatusCode.OK;
        return new HttpResponseMessage(status);
    }

    private sealed class Answering(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => answer(request);
    }
}
