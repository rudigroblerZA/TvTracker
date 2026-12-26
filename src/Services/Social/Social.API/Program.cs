using Social.API.Apis;
using Social.API.IntegrationEvents;
using Social.API.Notifications;
using Social.API.Services;
using Social.Data;
using TvTracker;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;
using TvTracker.UserPlans;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddDefaultAuthentication();
builder.AddFeatureFlags();
builder.Services.AddCopiedUserPlans<SocialContext>();

builder.AddNpgsqlDbContext<SocialContext>("socialdb", configureSettings: s => s.ConnectionString = ConnectionPool.Limit(s.ConnectionString));
builder.Services.AddDatabaseInitializer<SocialContext>(async (db, services, ct) =>
    // Notifications was a service with a database of its own: members' rows come across once, before anything is
    // answered (MergedDatabases).
    await MergedDatabases.MoveAsync(db, builder.Configuration.GetConnectionString("socialdb")!, services.GetRequiredService<TimeProvider>(),
        services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(MergedDatabases)), ct));

// Notifications was a service of its own: what still waits in its queue is handled here
// (MergedServices.Queues).
builder.AddRabbitMQEventBus("eventbus", MergedServices.Queues)
    .AddSubscription<UserPlanChangedIntegrationEvent, PlanCopyHandlers<SocialContext>>()
    .AddSubscription<UserProfileSnapshotIntegrationEvent, PlanCopyHandlers<SocialContext>>()
    .AddSubscription<ShowAddedIntegrationEvent, CatalogEventHandlers>()
    .AddSubscription<ShowUpdatedIntegrationEvent, CatalogEventHandlers>()
    .AddSubscription<EpisodesScheduledIntegrationEvent, CatalogEventHandlers>()
    .AddSubscription<EpisodeScheduledIntegrationEvent, CatalogEventHandlers>()
    .AddSubscription<UserRegisteredIntegrationEvent, ProfileEventHandlers>()
    .AddSubscription<UserProfileUpdatedIntegrationEvent, ProfileEventHandlers>()
    .AddSubscription<UserProfileSnapshotIntegrationEvent, ProfileEventHandlers>()
    .AddSubscription<UserDeletedIntegrationEvent, ProfileEventHandlers>()
    .AddSubscription<EpisodeWatchedIntegrationEvent, ActivityEventHandlers>()
    .AddSubscription<EpisodeUnwatchedIntegrationEvent, ActivityEventHandlers>()
    .AddSubscription<ShowCompletedIntegrationEvent, ActivityEventHandlers>()
    .AddSubscription<ShowFollowedIntegrationEvent, ActivityEventHandlers>()
    .AddSubscription<ShowUnfollowedIntegrationEvent, ActivityEventHandlers>()
    .AddSubscription<ShowRatedIntegrationEvent, ActivityEventHandlers>()
    .AddSubscription<ShowRatingRemovedIntegrationEvent, ActivityEventHandlers>()
    .AddSubscription<EpisodeWatchedIntegrationEvent, UserStateHandlers>()
    .AddSubscription<EpisodeUnwatchedIntegrationEvent, UserStateHandlers>()
    .AddSubscription<ShowFollowedIntegrationEvent, UserStateHandlers>()
    .AddSubscription<ShowUnfollowedIntegrationEvent, UserStateHandlers>()
    .AddSubscription<ShowRatedIntegrationEvent, UserStateHandlers>()
    .AddSubscription<ShowRatingRemovedIntegrationEvent, UserStateHandlers>()
    .AddSubscription<TrackingSnapshotIntegrationEvent, UserStateHandlers>()
    .AddSubscription<RatingsSnapshotIntegrationEvent, UserStateHandlers>()
    .AddSubscription<ListSharedIntegrationEvent, SharedListHandlers>()
    .AddSubscription<ListUnsharedIntegrationEvent, SharedListHandlers>()
    .AddSubscription<TrackingSnapshotIntegrationEvent, SharedListHandlers>()
    // Alerts (Notifications/). The group and league news are Social's own events, heard here like anyone else's.
    // An alert for a show's every follower is only set down as it is heard, and made by a worker (AlertQueue.cs).
    .AddShowAlerts()
    .AddSubscription<UserRegisteredIntegrationEvent, NotificationProfileHandlers>()
    .AddSubscription<UserProfileUpdatedIntegrationEvent, NotificationProfileHandlers>()
    .AddSubscription<TasteMatchAnsweredIntegrationEvent, TasteMatchNotificationHandler>()
    .AddSubscription<GroupPickDecidedIntegrationEvent, GroupPickNotificationHandler>()
    .AddSubscription<GroupNewsIntegrationEvent, GroupNewsNotificationHandler>()
    .AddSubscription<PlotTwistNewsIntegrationEvent, PlotTwistNotificationHandler>()
    .AddSubscription<BillingNoticeIntegrationEvent, BillingNoticeHandler>();
builder.Services.AddIntegrationEventOutbox<SocialContext>();
builder.Services.AddSingleton(TimeProvider.System);

// Backfill on first start; the sync worker's internal replay endpoint.
builder.Services.AddServiceToken("Internal", IdentitySettings.InternalClient);
builder.Services.AddHttpClient<CatalogReplayRequester>(http => http.BaseAddress = new Uri("https+http://catalog-sync/"))
    .AddHttpMessageHandler<ServiceTokenHandler>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<CatalogReplayRequester>());

builder.Services.AddHostedService<Social.API.Picks.DueRoundCloser>();
builder.Services.AddHostedService<Social.API.Predictions.LeagueSettler>();

// Alerts. Each channel logs instead of sending until its configuration is set
// (NotificationHubs:ConnectionString, WebPush:PrivateKey, Email:ConnectionString/SenderAddress).
builder.Services.AddScoped<NotificationFanOut>();
builder.Services.AddScoped<NotificationHubPush>();
builder.Services.AddScoped<IChannelSender>(sp => sp.GetRequiredService<NotificationHubPush>());
// One try and no shared circuit breaker: DeliveryWorker tries again itself, a push service that took a message but
// answered late would be sent it twice, and one push service's trouble isn't the others'.
builder.Services.AddHttpClient(WebPushSender.ClientName, client => client.Timeout = TimeSpan.FromSeconds(15))
    .ConfigurePrimaryHttpMessageHandler(PushServiceConnections.CreateHandler)
    .WithoutResilience();
builder.Services.AddScoped<IChannelSender, WebPushSender>();
builder.Services.AddScoped<IChannelSender, EmailSender>();
builder.Services.AddSingleton<TestNotifier>();
builder.Services.AddHostedService<DeliveryWorker>();
builder.Services.AddSingleton<HubRemovalSignal>().AddHostedService<HubRemovalWorker>();

// The weekly digest reads the coming week from Catalog.API's schedule.
builder.Services.AddHttpClient<CatalogSchedule>(http => http.BaseAddress = new Uri("https+http://catalog-api/"));
builder.Services.AddScoped<WeeklyDigest>();
builder.Services.AddHostedService<DigestWorker>();
builder.Services.AddHostedService<InboxRetention>();

builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

var app = builder.Build();

app.MapDefaultEndpoints();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseDefaultAuthentication();
app.UseErasedMemberCheck<SocialContext>();

app.MapGet("/api/v1/status", () => new { Service = "social-api", Status = "ok" });
app.MapSocialApi();
app.MapTogetherApi();
app.MapGroupsApi();
app.MapTonightTogetherApi();
app.MapPredictionsApi();
app.MapBlocksInternalApi();
app.MapNotificationsApi();

app.Run();
