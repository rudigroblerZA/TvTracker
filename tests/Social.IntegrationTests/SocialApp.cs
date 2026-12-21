using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using OpenFeature;
using OpenFeature.Hosting.Providers.Memory;
using Social.API.Apis;
using Social.Data;
using TvTracker;
using TvTracker.Tests;
using TvTracker.UserPlans;

namespace Social.IntegrationTests;

/// <summary>
/// Social.API's endpoints on an in-memory server, for one test class: the routes as the service maps them, with their
/// sign-in rules, flag gates and rate limits, over a real social database of the class's own. What stands in for the
/// rest of the service's surroundings:
/// <list type="bullet">
/// <item><b>Sign-in:</b> <see cref="TestSignIn"/>: a request is the member's its header names. <see cref="Service"/>
/// signs in as another service does, with the internal client's service account.</item>
/// <item><b>Flags:</b> every flag is on.</item>
/// <item><b>Plans:</b> the service's own copy, as deployed; a member with no row is on the free plan.</item>
/// <item><b>The clock:</b> <see cref="Time"/>, which starts at <see cref="Now"/>.</item>
/// <item><b>Rate limits:</b> as deployed, but a member may search for people <see cref="PeopleSearches"/> times
/// before waiting, so a test reaches the limit in a few requests.</item>
/// </list>
/// The endpoints publish no events, so there is no event bus.
/// </summary>
public sealed class SocialApp(PostgresServer server) : IAsyncLifetime
{
    public static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// How many searches for people a member may make in a row.
    /// </summary>
    public const int PeopleSearches = 5;

    private const string ServiceAccountPrefix = "service-account-";

    private string connectionString = "";
    private WebApplication? app;

    public FakeTimeProvider Time { get; } = new(Now);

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
        builder.Configuration["RateLimits:PeopleSearchBurst"] = $"{PeopleSearches}";
        builder.Configuration["RateLimits:PeopleSearchPerMinute"] = "1";

        builder.Services.AddDbContext<SocialContext>(options => options.UseNpgsql(connectionString));
        builder.Services.AddMemoryCache();
        builder.Services.AddSingleton<TimeProvider>(Time);
        builder.Services.AddSingleton(new Branding());
        // The outbox as the service has it, with a bus that only remembers what it was given.
        builder.Services.AddSingleton<TvTracker.EventBus.IEventBus>(Bus);
        builder.Services.AddScoped<TvTracker.Persistence.IIntegrationEventOutbox, TvTracker.Persistence.IntegrationEventOutbox<SocialContext>>();

        builder.Services.AddOpenFeature(openFeature => openFeature.AddInMemoryProvider(_ => TestApi.AllFlagsOn()));
        builder.Services.AddScoped<CachedFlags>();
        builder.Services.AddCopiedUserPlans<SocialContext>();

        builder.Services.AddTestSignIn();
        builder.Services.AddTransient<IClaimsTransformation, ServiceAccountClient>();
        builder.Services.AddAuthorization(options => options.AddPolicy(AuthenticationExtensions.InternalPolicy, policy => policy
            .RequireAuthenticatedUser()
            .RequireAssertion(context => AuthenticationExtensions.IsInternalCaller(context.User, [IdentitySettings.InternalClient]))));
        builder.Services.AddClientRateLimiting(builder.Configuration);
        builder.Services.AddProblemDetails();

        app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapSocialApi();
        app.MapTogetherApi();
        app.MapGroupsApi();
        app.MapTonightTogetherApi();
        app.MapPredictionsApi();
        app.MapBlocksInternalApi();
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
    public SocialContext Context(params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<SocialContext>().UseNpgsql(connectionString).AddInterceptors(interceptors).Options);

    /// <summary>
    /// A client whose requests are the member's.
    /// </summary>
    public HttpClient ClientFor(string userId, string? name = null, string? username = null) =>
        app!.GetTestClient().SignedInAs(userId, name, username);

    /// <summary>
    /// A client whose requests are another service's: the service account of the Keycloak client it signs in as.
    /// </summary>
    public HttpClient Service(string client = IdentitySettings.InternalClient) =>
        app!.GetTestClient().SignedInAs($"service-{Guid.NewGuid():N}", username: ServiceAccountPrefix + client);

    /// <summary>
    /// A member with a profile, as Identity's events would have made it; gives their id.
    /// </summary>
    /// <summary>
    /// The handler that erases a member, on the app's clock. No notification hub is configured, so a device is only
    /// forgotten.
    /// </summary>
    public Social.API.IntegrationEvents.ProfileEventHandlers ProfileHandlers(SocialContext db) => ProfileHandlers(db, Time);

    public static Social.API.IntegrationEvents.ProfileEventHandlers ProfileHandlers(SocialContext db, TimeProvider time) => new(db, time,
        new Social.API.Notifications.NotificationHubPush(db, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Social.API.Notifications.NotificationHubPush>.Instance));

    public async Task<string> PersonAsync(string name, bool isPrivate = false, bool shares = true)
    {
        var userId = $"user-{Guid.NewGuid():N}";
        await using var db = Context();
        db.Profiles.Add(new Profile
        {
            UserId = userId,
            DisplayName = name,
            Private = isPrivate,
            ShareActivity = shares,
            UpdatedAtUtc = Time.GetUtcNow().UtcDateTime
        });
        await db.SaveChangesAsync(Ct);
        return userId;
    }

    /// <summary>
    /// Records that one member follows another, or has asked to when <paramref name="approved"/> is false.
    /// </summary>
    public async Task FollowsAsync(string followerId, string followeeId, bool approved = true)
    {
        await using var db = Context();
        db.Follows.Add(new UserFollow { FollowerId = followerId, FolloweeId = followeeId, Approved = approved, CreatedAtUtc = Time.GetUtcNow().UtcDateTime });
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>
    /// Adds the rows to the database.
    /// </summary>
    /// <summary>
    /// What the service has sent to the bus.
    /// </summary>
    public TvTracker.Tests.RecordingEventBus Bus { get; } = new();

    /// <summary>
    /// One look by the service's background closer of due rounds.
    /// </summary>
    public async Task CloseDueRoundsAsync()
    {
        await using var scope = app!.Services.CreateAsyncScope();
        await Social.API.Picks.DueRoundCloser.CloseDueAsync(scope.ServiceProvider, Ct);
    }

    /// <summary>
    /// One look by the service's background settler of Plot twist answers, which also reminds of leagues about to lock.
    /// </summary>
    public async Task SettleDueLeaguesAsync()
    {
        await using var scope = app!.Services.CreateAsyncScope();
        await Social.API.Predictions.LeagueSettler.LookAsync(scope.ServiceProvider, Ct);
    }

    public async Task HasAsync(params object[] rows)
    {
        await using var db = Context();
        db.AddRange(rows);
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>
    /// What a GET answers the client, read as <typeparamref name="T"/>; fails the test unless the answer is a success.
    /// </summary>
    public static async Task<T> GetAsync<T>(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url, Ct);
        return await ReadAsync<T>(response, $"GET {url}");
    }

    /// <summary>
    /// The answer's body read as <typeparamref name="T"/>; fails the test unless the answer is a success.
    /// </summary>
    public static async Task<T> ReadAsync<T>(HttpResponseMessage response, string what = "The request")
    {
        Assert.True(response.IsSuccessStatusCode, $"{what} answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    /// <summary>
    /// Fails the test unless the answer is a 400 that names the field with the message.
    /// </summary>
    public static async Task AssertRefusedAsync(HttpResponseMessage response, string field, string message)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(Ct);
        Assert.True(problem.GetProperty("errors").TryGetProperty(field, out var errors), $"No error for {field} in {problem}");
        Assert.Equal(message, errors[0].GetString());
    }

    /// <summary>
    /// Gives a service account the claim Keycloak's token names its client in, which <see cref="TestSignIn"/> has no
    /// header for: the client is the one the account's sign-in name ends with.
    /// </summary>
    private sealed class ServiceAccountClient : IClaimsTransformation
    {
        public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
        {
            if (principal.FindFirst("preferred_username")?.Value is { } name && name.StartsWith(ServiceAccountPrefix, StringComparison.Ordinal)
                && !principal.HasClaim(claim => claim.Type == "azp"))
            {
                var identity = new ClaimsIdentity(principal.Identity);
                identity.AddClaim(new Claim("azp", name[ServiceAccountPrefix.Length..]));
                return Task.FromResult(new ClaimsPrincipal(identity));
            }
            return Task.FromResult(principal);
        }
    }
}
