using System.Net;
using System.Net.Http.Json;
using Analytics.API.Apis;
using Analytics.API.Services;
using Analytics.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using OpenFeature;
using OpenFeature.Hosting.Providers.Memory;
using OpenFeature.Model;
using OpenFeature.Providers.Memory;
using TvTracker;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;
using TvTracker.Tests;
using TvTracker.UserPlans;

namespace Analytics.IntegrationTests;

/// <summary>
/// Analytics.API's endpoints on an in-memory server, for one test class: the routes as the service maps them
/// (<see cref="InsightsApi.MapInsightsApi"/>, <see cref="OpsApi.MapOpsApi"/>,
/// <see cref="RecommendationsApi.MapRecommendationsApi"/>), with their sign-in rule and flag gates,
/// over a real database of the class's own. What stands in for the rest of the service's surroundings:
/// <list type="bullet">
/// <item><b>Flags:</b> every flag is on, but those in <see cref="Off"/>. A paid insight's flag
/// (<see cref="FeatureFlags.PaidInsights"/>) carries the plan rule flagd.json gives it: off for a caller whose plan is
/// known and isn't a paid one, unless a class has put the flag in <see cref="OpenToEveryPlan"/>, as the flags page
/// can.</item>
/// <item><b>Plans:</b> the service's own copy (<c>user_plans</c>), as in the service; a member without a row is on
/// Free.</item>
/// <item><b>Sign-in:</b> a request with the test headers is that member's; one without is a visitor's.</item>
/// <item><b>The clock:</b> <see cref="Time"/>, which starts at <see cref="Now"/>.</item>
/// <item><b>Catalog, Social and the logo and poster hosts:</b> <see cref="Outside"/> answers for all of them; until a
/// class gives it an answer they can't be reached.</item>
/// </list>
/// The service has no event bus (its events go out through its outbox table), so there is none here.
/// </summary>
public sealed class AnalyticsApp(PostgresServer server) : IAsyncLifetime
{
    /// <summary>
    /// A Monday, midday.
    /// </summary>
    public static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private string connectionString = "";
    private WebApplication? app;

    public FakeTimeProvider Time { get; } = new(Now);

    /// <summary>
    /// Flags that are off for everyone. Set before the first request that asks about the flag: answers are kept a few
    /// seconds.
    /// </summary>
    public HashSet<string> Off { get; } = [];

    /// <summary>
    /// Paid insights' flags whose plan rule has been taken off. Set before the first request, as <see cref="Off"/>.
    /// </summary>
    public HashSet<string> OpenToEveryPlan { get; } = [];

    /// <summary>
    /// What another system answers a request with. Null, as it starts, is one that can't be reached.
    /// </summary>
    public Func<HttpRequestMessage, HttpResponseMessage>? Outside { get; set; }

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

        builder.Services.AddDbContext<AnalyticsContext>(options => options.UseNpgsql(connectionString));
        builder.Services.AddHybridCache();
        builder.Services.AddMemoryCache();
        builder.Services.AddSingleton<TimeProvider>(Time);

        builder.Services.AddOpenFeature(openFeature => openFeature.AddInMemoryProvider(_ => Flags()));
        builder.Services.AddScoped<CachedFlags>();
        builder.Services.AddCopiedUserPlans<AnalyticsContext>();

        builder.Services.AddTestSignIn();
        builder.Services.AddAuthorizationBuilder().AddPolicy(AuthenticationExtensions.InternalPolicy, policy => policy
            .RequireAuthenticatedUser()
            .RequireAssertion(context => AuthenticationExtensions.IsInternalCaller(context.User, [IdentitySettings.InternalClient])));
        builder.Services.AddClientRateLimiting(builder.Configuration);

        builder.Services.AddHttpClient("logos").ConfigurePrimaryHttpMessageHandler(() => new OutsideStandIn(this));
        builder.Services.AddHttpClient(TasteMatchApi.PosterClient).ConfigurePrimaryHttpMessageHandler(() => new OutsideStandIn(this));
        builder.Services.AddHttpClient<CatalogMatchClient>(http => http.BaseAddress = new Uri("http://catalog-api.invalid/"))
            .ConfigurePrimaryHttpMessageHandler(() => new OutsideStandIn(this));
        builder.Services.AddHttpClient<SocialBlocksClient>(http => http.BaseAddress = new Uri("http://social-api.invalid/"))
            .ConfigurePrimaryHttpMessageHandler(() => new OutsideStandIn(this));
        builder.Services.AddSingleton<MatchMetrics>();
        builder.Services.AddScoped<Recommender>();
        builder.Services.AddScoped<RecommendationStore>();
        builder.Services.AddSingleton(new Branding());
        builder.Services.AddProblemDetails();

        app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapOpsApi();
        app.MapInsightsApi();
        app.MapTasteMatchLinkApi();
        app.MapRecommendationsApi();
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
    public AnalyticsContext Context() => new(new DbContextOptionsBuilder<AnalyticsContext>().UseNpgsql(connectionString).Options);

    /// <summary>
    /// A client whose requests are the member's.
    /// </summary>
    public HttpClient ClientFor(string userId) => app!.GetTestClient().SignedInAs(userId);

    /// <summary>
    /// Puts the members on a paid plan, in the service's copy of plans.
    /// </summary>
    public async Task PutOnPlusAsync(params string[] userIds)
    {
        await using var db = Context();
        db.Plans.AddRange(userIds.Select(id => new UserPlanCopy { UserId = id, Plan = Plans.Plus, ChangedAtUtc = Now }));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// What a GET answers, read as <typeparamref name="T"/>; fails the test unless the answer is a success.
    /// </summary>
    public static async Task<T> GetAsync<T>(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url, TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, $"GET {url} answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        return (await response.Content.ReadFromJsonAsync<T>(TestContext.Current.CancellationToken))!;
    }

    /// <summary>
    /// The status a GET answers with.
    /// </summary>
    public static async Task<HttpStatusCode> StatusAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url, TestContext.Current.CancellationToken);
        return response.StatusCode;
    }

    private Dictionary<string, Flag> Flags()
    {
        var flags = TestApi.AllFlagsOn();
        var variants = new Dictionary<string, bool> { ["on"] = true, ["off"] = false };
        foreach (var flag in flags.Keys.ToList())
        {
            var paid = FeatureFlags.PaidInsights.Contains(flag);
            flags[flag] = new Flag<bool>(variants, "on", context =>
                Off.Contains(flag) ? "off"
                : paid && !OpenToEveryPlan.Contains(flag) && PlanOf(context) is { } plan && !FeatureFlags.PaidPlans.Contains(plan) ? "off"
                : "on");
        }
        return flags;
    }

    private static string? PlanOf(EvaluationContext context) =>
        context.TryGetValue(FeatureFlags.PlanAttribute, out var plan) ? plan?.AsString : null;

    private sealed class OutsideStandIn(AnalyticsApp owner) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            owner.Outside is { } answer
                ? Task.FromResult(answer(request))
                : throw new HttpRequestException("Nothing outside can be reached.");
    }
}
