using Catalog.API.Alerts;
using Catalog.API.Apis;
using Catalog.API.IntegrationEvents;
using Catalog.API.Services;
using Catalog.Data;
using Catalog.Embeddings;
using Catalog.Search;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TvTracker;
using TvTracker.IntegrationEvents;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddFeatureFlags();

// Catalog endpoints are public, but a signed-in caller's token identifies them for search rate limiting.
builder.AddDefaultAuthentication();

// Catalog.API owns the catalogdb schema; the sync worker waits for this service to be healthy.
builder.AddCatalogDbContext();
builder.Services.AddDatabaseInitializer<CatalogContext>(async (db, services, ct) =>
{
    // A migration may have just created the pgvector extension; connections opened earlier didn't know its types.
    // The initializer holds the context's connection open (its lock), so this asks the context for it rather than
    // opening it a second time.
    await db.Database.OpenConnectionAsync(ct);
    await ((NpgsqlConnection)db.Database.GetDbConnection()).ReloadTypesAsync(ct);
    await db.Database.CloseConnectionAsync();
});

builder.AddRedisDistributedCache("redis");
// Several cached answers are about the whole catalog (the universes, the degrees graph, character names, nanogenres)
// and outgrow the default 1 MB once a real catalog is imported. One over the limit is worked out again on every
// request, which is the slow path the cache is there to avoid.
builder.Services.AddHybridCache(options => options.MaximumPayloadBytes = 32 * 1024 * 1024);

builder.Services.AddSingleton(TimeProvider.System);

// Search asks the sync worker to import provider matches first; the worker owns provider calls and writes.
// No retries: when the worker is down, search should answer from the catalog straight away.
#pragma warning disable EXTEXP0001 // RemoveAllResilienceHandlers is experimental; it undoes the ServiceDefaults handler for this client.
builder.Services.AddServiceToken("Internal", IdentitySettings.InternalClient);
builder.Services.AddHttpClient<CatalogImportClient>(http => http.BaseAddress = new Uri("https+http://catalog-sync/"))
    .RemoveAllResilienceHandlers()
    .AddHttpMessageHandler<ServiceTokenHandler>();
// For the ops dashboard: the other services' stats, asked for as the internal client and skipped quickly when a
// service is down.
builder.Services.AddHttpClient("analytics", http =>
    {
        http.BaseAddress = new Uri("https+http://analytics-api/");
        http.Timeout = TimeSpan.FromSeconds(3);
    })
    .RemoveAllResilienceHandlers()
    .AddHttpMessageHandler<ServiceTokenHandler>();
builder.Services.AddHttpClient("research", http =>
    {
        http.BaseAddress = new Uri("https+http://research-api/");
        http.Timeout = TimeSpan.FromSeconds(3);
    })
    .RemoveAllResilienceHandlers()
    .AddHttpMessageHandler<ServiceTokenHandler>();
builder.Services.AddHttpClient("catalog-sync", http =>
    {
        http.BaseAddress = new Uri("https+http://catalog-sync/");
        http.Timeout = TimeSpan.FromSeconds(3);
    })
    .RemoveAllResilienceHandlers()
    .AddHttpMessageHandler<ServiceTokenHandler>();
#pragma warning restore EXTEXP0001
builder.Services.AddSearchRateLimiting(builder.Configuration);

// Search also lists shows similar in meaning to the term, by comparing its vector with the sync worker's show vectors.
builder.Services.AddLocalEmbeddings(builder.Configuration, ShowEmbedding.Dimensions);
builder.Services.AddCatalogSearch();
builder.Services.AddSingleton<Universes>();
builder.Services.AddSingleton<DegreesGraph>();
builder.Services.AddSingleton<Crossovers>();

// Affiliate programs are Financials.API's; where-to-watch links are built from the copy it publishes.
builder.Services.AddScoped<CopiedAffiliatePrograms>();

// Publishes crossover alerts and where-to-watch clicks; hears the affiliate programs Financials.API publishes.
builder.AddRabbitMQEventBus("eventbus")
    .AddSubscription<AffiliateProgramsChangedIntegrationEvent, AffiliateProgramsChangedHandler>();
builder.Services.AddIntegrationEventOutbox<CatalogContext>();
builder.Services.AddMemoryCache();
builder.Services.AddHostedService<CrossoverAlerts>();
builder.Services.AddAlert<DeadLettersAlert>();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

var app = builder.Build();

app.MapDefaultEndpoints();

app.UseDefaultAuthentication();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    // Developer dashboard at /ops; not signed in, so Development only.
    app.MapOpsApi();
}

app.MapGet("/api/v1/status", () => new { Service = "catalog-api", Status = "ok" });
app.MapCatalogApi();
app.MapDeadLettersApi();
// The ops dashboard for app admins, which the web app serves at /ops.
app.MapAdminOpsApi();

app.Run();
