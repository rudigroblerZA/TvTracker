using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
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
using TvTracker.UserPlans;

namespace Catalog.IntegrationTests;

/// <summary>
/// Catalog.API's follow, watch, schedule and list endpoints on an in-memory server, for one test class: the routes as
/// the service maps them, with their sign-in rules, flag gates and rate limits, over a real database of the class's own. What stands in
/// for the rest of the service's surroundings:
/// <list type="bullet">
/// <item><b>Sign-in:</b> <see cref="TestSignIn"/>: a request is the member's its header names.</item>
/// <item><b>Flags:</b> every flag is on.</item>
/// <item><b>Plans:</b> the service's own copy, as deployed; a member with no row is on the free plan.</item>
/// <item><b>The clock:</b> <see cref="Time"/>, which starts at <see cref="Now"/>.</item>
/// <item><b>The event bus:</b> <see cref="Bus"/>, a list.</item>
/// </list>
/// </summary>
public sealed class TrackingApp(PostgresServer server) : IAsyncLifetime
{
    public static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private string connectionString = "";
    private WebApplication? app;

    public FakeTimeProvider Time { get; } = new(Now);

    public RecordingEventBus Bus { get; } = new();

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

        builder.Services.AddDbContext<CatalogContext>(options => options.UseNpgsql(connectionString, npgsql => npgsql.UseVector()));
        builder.Services.AddHybridCache();
        builder.Services.AddMemoryCache();
        builder.Services.AddSingleton<TimeProvider>(Time);
        builder.Services.AddSingleton<TvTracker.EventBus.IEventBus>(Bus);
        // The outbox alone, without the jobs that send it on and clear it out.
        builder.Services.AddScoped<IIntegrationEventOutbox, IntegrationEventOutbox<CatalogContext>>();

        builder.Services.AddOpenFeature(openFeature => openFeature.AddInMemoryProvider(_ => TestApi.AllFlagsOn()));
        builder.Services.AddScoped<CachedFlags>();
        builder.Services.AddCopiedUserPlans<CatalogContext>();

        builder.Services.AddTestSignIn();
        builder.Services.AddClientRateLimiting(builder.Configuration);

        builder.Services.AddScoped<UserCache>();
        builder.Services.AddSingleton<FollowMetrics>();
        builder.Services.AddScoped<TrackingService>();
        builder.Services.AddProblemDetails();

        app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapFollowsApi();
        app.MapMyScheduleApi();
        app.MapListsApi();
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
    public HttpClient ClientFor(string userId) => app!.GetTestClient().SignedInAs(userId);

    /// <summary>
    /// What a GET answers the client, read as <typeparamref name="T"/>; fails the test unless the answer is a success.
    /// </summary>
    public static async Task<T> GetAsync<T>(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url, TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, $"GET {url} answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        return (await response.Content.ReadFromJsonAsync<T>(TestContext.Current.CancellationToken))!;
    }
}
