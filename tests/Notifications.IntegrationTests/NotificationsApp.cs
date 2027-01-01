using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Social.API.Notifications;
using Social.Data;
using OpenFeature;
using OpenFeature.Hosting.Providers.Memory;
using TvTracker;
using TvTracker.Tests;

namespace Notifications.IntegrationTests;

/// <summary>
/// The alerts' endpoints of Social.API on an in-memory server, for one test class: the routes as the service maps them
/// (<see cref="NotificationsApi.MapNotificationsApi"/>), with their sign-in rules and flag gate, over a real
/// database of the class's own. What stands in for the rest of the service's surroundings:
/// <list type="bullet">
/// <item><b>Sign-in:</b> <see cref="TestSignIn"/>: a request is the member's its header names.</item>
/// <item><b>Flags:</b> every flag is on.</item>
/// <item><b>The clock:</b> <see cref="Time"/>, which starts at <see cref="Now"/>.</item>
/// <item><b>Notification Hubs:</b> not configured, as on a developer's machine: a device is stored and no more.</item>
/// <item><b>Catalog's schedule:</b> not there unless a test gives <see cref="Schedule"/> an answer.</item>
/// <item><b>The workers</b> (delivery, digest, retention) and the event handlers: not running.</item>
/// </list>
/// </summary>
public sealed class NotificationsApp(PostgresServer server) : IAsyncLifetime
{
    public static readonly DateTimeOffset Now = new(2031, 5, 7, 20, 0, 0, TimeSpan.Zero);

    /// <summary>How many test notifications a member may have sent before they are told to wait.</summary>
    public const int TestsPerHour = 3;

    private string connectionString = "";
    private WebApplication? app;

    public FakeTimeProvider Time { get; } = new(Now);

    /// <summary>
    /// What Catalog answers a request for the schedule with. Null, as it starts, is a Catalog that can't be reached.
    /// </summary>
    public Func<HttpRequestMessage, HttpResponseMessage>? Schedule { get; set; }

    /// <summary>
    /// The service's configuration, for a test to set a key the endpoints read on each request.
    /// </summary>
    public IConfiguration Configuration => app!.Configuration;

    /// <summary>
    /// A visitor's client.
    /// </summary>
    public HttpClient Visitor { get; private set; } = null!;

    /// <summary>
    /// Raised when a phone is removed; the worker it wakes doesn't run here.
    /// </summary>
    public HubRemovalSignal PhoneRemoved { get; } = new();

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

        builder.Services.AddDbContext<SocialContext>(options => options.UseNpgsql(connectionString));
        builder.Services.AddMemoryCache();
        builder.Services.AddSingleton<TimeProvider>(Time);

        builder.Services.AddOpenFeature(openFeature => openFeature.AddInMemoryProvider(_ => TestApi.AllFlagsOn()));
        builder.Services.AddScoped<CachedFlags>();

        builder.Services.AddTestSignIn();

        builder.Services.AddSingleton(new Branding());
        builder.Services.AddSingleton(PhoneRemoved);
        builder.Services.AddScoped<NotificationHubPush>();
        builder.Services.AddScoped<IChannelSender>(sp => sp.GetRequiredService<NotificationHubPush>());
        builder.Services.AddHttpClient(WebPushSender.ClientName);
        builder.Services.AddScoped<IChannelSender, WebPushSender>();
        builder.Services.AddScoped<IChannelSender, EmailSender>();
        builder.Services.AddSingleton<TestNotifier>();
        builder.Configuration["RateLimits:TestNotificationsPerHour"] = $"{TestsPerHour}";
        builder.Services.AddClientRateLimiting(builder.Configuration);
        builder.Services.AddHttpClient<CatalogSchedule>(http => http.BaseAddress = new Uri("http://catalog-api.invalid/"))
            .ConfigurePrimaryHttpMessageHandler(() => new CatalogStandIn(this));
        builder.Services.AddScoped<WeeklyDigest>();
        builder.Services.AddProblemDetails();

        app = builder.Build();
        app.UseDefaultAuthentication();
        app.MapNotificationsApi();
        // A member's alerts are a part of Social's export, which is asked for here as the service maps it.
        Social.API.Apis.SocialApi.MapExportApi(app);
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
    public SocialContext Context() => new(new DbContextOptionsBuilder<SocialContext>().UseNpgsql(connectionString).Options);

    /// <summary>
    /// A client whose requests are the member's, signed in with the email if one is given.
    /// </summary>
    public HttpClient ClientFor(string userId, string? email = null, bool? emailVerified = null) =>
        app!.GetTestClient().SignedInAs(userId, email: email, emailVerified: emailVerified);

    /// <summary>
    /// What a GET answers the client, read as <typeparamref name="T"/>; fails the test unless the answer is a success.
    /// </summary>
    public static async Task<T> GetAsync<T>(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url, Ct);
        Assert.True(response.IsSuccessStatusCode, $"GET {url} answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    private sealed class CatalogStandIn(NotificationsApp app) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            app.Schedule is { } answer ? Task.FromResult(answer(request)) : throw new HttpRequestException("Catalog can't be reached.");
    }
}
