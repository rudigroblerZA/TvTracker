using Analytics.Data;
using Analytics.Worker;
using Analytics.Worker.Insights;
using Analytics.Worker.IntegrationEvents;
using TvTracker;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;
using TvTracker.UserPlans;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

// The schema is created by Analytics.API; the AppHost starts this worker once that service is healthy.
builder.AddNpgsqlDbContext<AnalyticsContext>("analyticsdb", configureSettings: s => s.ConnectionString = ConnectionPool.Limit(s.ConnectionString));

builder.AddRabbitMQEventBus("eventbus", MergedServices.Queues)
    .AddSubscription<ShowAddedIntegrationEvent, CatalogEventHandlers>()
    .AddSubscription<ShowUpdatedIntegrationEvent, CatalogEventHandlers>()
    .AddSubscription<PeopleCareersUpdatedIntegrationEvent, CatalogEventHandlers>()
    .AddSubscription<PeopleCastCreditsUpdatedIntegrationEvent, CatalogEventHandlers>()
    .AddSubscription<ShowStatusChangedIntegrationEvent, CatalogEventHandlers>()
    .AddSubscription<EpisodesScheduledIntegrationEvent, CatalogEventHandlers>()
    .AddSubscription<SeasonAnnouncedIntegrationEvent, CatalogEventHandlers>()
    .AddSubscription<ShowNanogenresChangedIntegrationEvent, CatalogEventHandlers>()
    .AddSubscription<ShowRatedIntegrationEvent, RatingEventHandlers>()
    .AddSubscription<ShowRatingRemovedIntegrationEvent, RatingEventHandlers>()
    .AddSubscription<EpisodeRatedIntegrationEvent, RatingEventHandlers>()
    .AddSubscription<EpisodeRatingRemovedIntegrationEvent, RatingEventHandlers>()
    .AddSubscription<EpisodeWatchedIntegrationEvent, TrackingEventHandlers>()
    .AddSubscription<EpisodeUnwatchedIntegrationEvent, TrackingEventHandlers>()
    .AddSubscription<ShowFollowedIntegrationEvent, TrackingEventHandlers>()
    .AddSubscription<ShowUnfollowedIntegrationEvent, TrackingEventHandlers>()
    .AddSubscription<TrackingSnapshotIntegrationEvent, SnapshotHandlers>()
    .AddSubscription<RatingsSnapshotIntegrationEvent, SnapshotHandlers>()
    .AddSubscription<UserDeletedIntegrationEvent, UserDeletedHandler>()
    .AddSubscription<UserPlanChangedIntegrationEvent, PlanCopyHandlers<AnalyticsContext>>()
    .AddSubscription<UserProfileSnapshotIntegrationEvent, PlanCopyHandlers<AnalyticsContext>>();

// Publishes show tags for the catalog's search filter.
builder.Services.AddIntegrationEventOutbox<AnalyticsContext>();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddInsights();
builder.Services.AddScoped<SeasonCallScorer>();
builder.Services.AddSingleton<InsightsRunStatus>();
builder.Services.AddAlert<InsightsRunAlert>();
builder.Services.AddHostedService<InsightsRefresher>();
// Members' "for you" lists, worked out again as what they follow, watch and rate changes.
builder.Services.AddScoped<Recommender>();
builder.Services.AddScoped<RecommendationStore>();
builder.Services.AddHostedService<RecommendationRefresher>();

// Backfill on first start; the sync worker's internal replay endpoint.
builder.Services.AddServiceToken("Internal", IdentitySettings.InternalClient);
builder.Services.AddHttpClient<CatalogReplayRequester>(http => http.BaseAddress = new Uri("https+http://catalog-sync/"))
    .AddHttpMessageHandler<ServiceTokenHandler>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<CatalogReplayRequester>());

var app = builder.Build();

// A web host only for /health: the AppHost waits for "queue bound and consuming" before starting the catalog sync worker.
app.MapDefaultEndpoints();

app.Run();
