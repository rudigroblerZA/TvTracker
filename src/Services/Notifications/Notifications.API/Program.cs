using Notifications.API.Apis;
using Notifications.API.IntegrationEvents;
using Notifications.API.Services;
using Notifications.Data;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddDefaultAuthentication();
builder.AddFeatureFlags();

builder.AddNpgsqlDbContext<NotificationsContext>("notificationsdb", configureSettings: s => s.ConnectionString = ConnectionPool.Limit(s.ConnectionString));
builder.Services.AddDatabaseInitializer<NotificationsContext>(baseline: "InitialCreate");

builder.AddRabbitMQEventBus("eventbus")
    .AddSubscription<EpisodeAiredIntegrationEvent, CatalogNotificationHandlers>()
    .AddSubscription<SeasonAnnouncedIntegrationEvent, CatalogNotificationHandlers>()
    .AddSubscription<ShowStatusChangedIntegrationEvent, CatalogNotificationHandlers>()
    .AddSubscription<SeasonVerdictIntegrationEvent, AnalyticsNotificationHandlers>()
    .AddSubscription<CrossoverScheduledIntegrationEvent, CrossoverNotificationHandler>()
    .AddSubscription<ShowFollowedIntegrationEvent, UserEventHandlers>()
    .AddSubscription<ShowUnfollowedIntegrationEvent, UserEventHandlers>()
    .AddSubscription<TrackingSnapshotIntegrationEvent, UserEventHandlers>()
    .AddSubscription<UserRegisteredIntegrationEvent, UserEventHandlers>()
    .AddSubscription<UserProfileUpdatedIntegrationEvent, UserEventHandlers>()
    .AddSubscription<UserDeletedIntegrationEvent, UserEventHandlers>()
    .AddSubscription<TasteMatchAnsweredIntegrationEvent, TasteMatchNotificationHandler>()
    .AddSubscription<GroupPickDecidedIntegrationEvent, GroupPickNotificationHandler>()
    .AddSubscription<GroupNewsIntegrationEvent, GroupNewsNotificationHandler>()
    .AddSubscription<PlotTwistNewsIntegrationEvent, PlotTwistNotificationHandler>()
    .AddSubscription<BillingNoticeIntegrationEvent, BillingNoticeHandler>();
builder.Services.AddIntegrationEventOutbox<NotificationsContext>();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<NotificationFanOut>();

// Delivery channels. Each logs instead of sending until its configuration is set
// (NotificationHubs:ConnectionString, WebPush:PublicKey/PrivateKey, Email:ConnectionString/SenderAddress).
builder.Services.AddScoped<NotificationHubPush>();
builder.Services.AddScoped<IChannelSender>(sp => sp.GetRequiredService<NotificationHubPush>());
builder.Services.AddScoped<IChannelSender, WebPushSender>();
builder.Services.AddScoped<IChannelSender, EmailSender>();
builder.Services.AddHostedService<DeliveryWorker>();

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

app.MapGet("/api/v1/status", () => new { Service = "notifications-api", Status = "ok" });
app.MapNotificationsApi();

app.Run();
