using System.Collections.Immutable;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Catalog.API.Apis;
using Catalog.API.Services;
using Catalog.Data;
using Catalog.Embeddings;
using Catalog.Search;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using OpenFeature;
using OpenFeature.Hosting.Providers.Memory;
using OpenFeature.Providers.Memory;
using TvTracker;
using TvTracker.Persistence;
using TvTracker.Tests;

namespace Catalog.IntegrationTests;

/// <summary>
/// Catalog.API's endpoints on an in-memory server, for one test class: the routes as the service maps them
/// (<see cref="CatalogApi.MapCatalogApi"/>), with their flag gates, sign-in rules and rate limits, over a real catalog
/// database of the class's own. What stands in for the rest of the service's surroundings:
/// <list type="bullet">
/// <item><b>Flags:</b> every flag is on for everyone but the member <see cref="MemberWithoutFlags"/>, for whom every flag
/// is off, so a test can see a gated endpoint closed.</item>
/// <item><b>Sign-in:</b> a request with the <see cref="UserHeader"/> header is that member's; one without is a visitor's.</item>
/// <item><b>The clock:</b> <see cref="Time"/>, which starts at <see cref="Now"/>.</item>
/// <item><b>The sync worker:</b> not there unless a class gives <see cref="SyncWorker"/> an answer; a search that would
/// ask it to import carries on without, as it does when the worker is down.</item>
/// <item><b>The embedding model:</b> one that knows no term, so search matches by title only.</item>
/// <item><b>The event bus:</b> <see cref="Bus"/>, a list.</item>
/// </list>
/// </summary>
public sealed class CatalogApp(PostgresServer server) : IAsyncLifetime
{
    public const string UserHeader = "X-Test-User";

    /// <summary>
    /// The member every flag is off for.
    /// </summary>
    public const string MemberWithoutFlags = "member-without-flags";

    public static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private string connectionString = "";
    private WebApplication? app;

    public FakeTimeProvider Time { get; } = new(Now);

    public RecordingEventBus Bus { get; } = new();

    /// <summary>
    /// What the sync worker answers a request with. Null, as it starts, is a worker that can't be reached.
    /// </summary>
    public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? SyncWorker { get; set; }

    /// <summary>
    /// A visitor's client.
    /// </summary>
    public HttpClient Client { get; private set; } = null!;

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

        builder.Services.AddOpenFeature(openFeature => openFeature.AddInMemoryProvider(_ => AllFlagsOn()));
        builder.Services.AddScoped<CachedFlags>();

        builder.Services.AddAuthentication(HeaderSignIn.Name).AddScheme<AuthenticationSchemeOptions, HeaderSignIn>(HeaderSignIn.Name, null);
        builder.Services.AddAuthorization(options => options.AddPolicy(AuthenticationExtensions.InternalPolicy, policy => policy
            .RequireAuthenticatedUser()
            .RequireAssertion(context => AuthenticationExtensions.IsInternalCaller(context.User, [IdentitySettings.InternalClient]))));
        builder.Services.AddSearchRateLimiting(builder.Configuration);

        builder.Services.AddHttpClient<CatalogImportClient>(http => http.BaseAddress = new Uri("http://catalog-sync.invalid/"))
            .ConfigurePrimaryHttpMessageHandler(() => new SyncWorkerStandIn(this));
        builder.Services.AddSingleton(new EmbeddingModel { Id = "test-model", MaxDistance = 0.5 });
        builder.Services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new NoMeanings());
        builder.Services.AddCatalogSearch();
        builder.Services.AddSingleton<Universes>();
        builder.Services.AddSingleton<DegreesGraph>();
        builder.Services.AddSingleton<Crossovers>();
        builder.Services.AddScoped<CopiedAffiliatePrograms>();
        builder.Services.AddProblemDetails();

        app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapCatalogApi();
        await app.StartAsync();
        Client = app.GetTestClient();
    }

    public async ValueTask DisposeAsync()
    {
        Client?.Dispose();
        if (app is not null)
        {
            await app.DisposeAsync();
        }
    }

    /// <summary>
    /// A context of its own, for a test to fill the catalog with or read it back.
    /// </summary>
    public CatalogContext Context() =>
        new(new DbContextOptionsBuilder<CatalogContext>().UseNpgsql(connectionString, npgsql => npgsql.UseVector()).Options);

    /// <summary>
    /// A client whose requests are the member's.
    /// </summary>
    public HttpClient ClientFor(string userId)
    {
        var client = app!.GetTestClient();
        client.DefaultRequestHeaders.Add(UserHeader, userId);
        return client;
    }

    /// <summary>
    /// What a GET answers, read as <typeparamref name="T"/>; fails the test unless the answer is a success.
    /// </summary>
    public async Task<T> GetAsync<T>(string url)
    {
        using var response = await Client.GetAsync(url, TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, $"GET {url} answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        return (await response.Content.ReadFromJsonAsync<T>(TestContext.Current.CancellationToken))!;
    }

    private static Dictionary<string, Flag> AllFlagsOn() => typeof(FeatureFlags)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(f => f is { IsLiteral: true } && f.FieldType == typeof(string))
        .Select(f => (string)f.GetRawConstantValue()!)
        .Distinct()
        .ToDictionary(
            flag => flag,
            flag => (Flag)new Flag<bool>(new Dictionary<string, bool> { ["on"] = true, ["off"] = false }, "on",
                context => context.TargetingKey == MemberWithoutFlags ? "off" : "on"));

    /// <summary>
    /// Signs a request in as the member its <see cref="UserHeader"/> header names.
    /// </summary>
    private sealed class HeaderSignIn(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string Name = "test";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers[UserHeader].FirstOrDefault() is not { Length: > 0 } userId)
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }
            var identity = new ClaimsIdentity([new Claim("sub", userId), new Claim("name", userId)], Name, "name", "role");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Name)));
        }
    }

    private sealed class SyncWorkerStandIn(CatalogApp app) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            app.SyncWorker is { } answer ? answer(request, cancellationToken) : throw new HttpRequestException("The sync worker can't be reached.");
    }

    /// <summary>
    /// A model for which no term means what any show does: every term comes out along an axis no show's vector uses.
    /// </summary>
    private sealed class NoMeanings : IEmbeddingGenerator<string, Embedding<float>>
    {
        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
        {
            var nothing = new float[ShowEmbedding.Dimensions];
            nothing[^1] = 1;
            return Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(values.Select(_ => new Embedding<float>(nothing))));
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
