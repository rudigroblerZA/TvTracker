using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Financials.API.Apis;
using Financials.API.IntegrationEvents;
using Financials.API.Payments;
using Financials.API.Services;
using Financials.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using OpenFeature;
using OpenFeature.Hosting.Providers.Memory;
using OpenFeature.Providers.Memory;
using TvTracker;
using TvTracker.IntegrationEvents;
using TvTracker.Payments;
using TvTracker.Persistence;
using TvTracker.Tests;

namespace Financials.IntegrationTests;

/// <summary>
/// Financials.API's endpoints on an in-memory server, for one test class: the routes as the service maps them, with
/// their sign-in rules, flag gates and rate limits, over a real financials database of the class's own. What stands in
/// for the rest of the service's surroundings:
/// <list type="bullet">
/// <item><b>Sign-in:</b> <see cref="TestSignIn"/>: a request is the member's its headers name. The app's admin is
/// whoever signs in as <see cref="AdminUsername"/>.</item>
/// <item><b>Flags:</b> every flag is on, but those in <see cref="Off"/>. An answer is kept a few seconds for each
/// member, so a test that turns one off asks as a member of its own.</item>
/// <item><b>Payments:</b> configuration sells through the test provider (<see cref="Settings"/>); Stripe and Polar are
/// the service's own classes, whose calls go to <see cref="Outside"/>.</item>
/// <item><b>Identity</b> (asked for a buyer's region, and the accounts): <see cref="Outside"/> again.</item>
/// <item><b>The clock:</b> <see cref="Time"/>, which starts at <see cref="Now"/>.</item>
/// <item><b>The event bus:</b> <see cref="Bus"/>, a list.</item>
/// </list>
/// </summary>
public class FinancialsApp(PostgresServer server) : IAsyncLifetime
{
    public const string AdminUsername = "site-admin";

    /// <summary>
    /// What the test provider's webhooks are signed with.
    /// </summary>
    public const string TestWebhookSecret = "the-test-providers-secret";

    public static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private string connectionString = "";
    private WebApplication? app;

    public FakeTimeProvider Time { get; } = new(Now);

    public RecordingEventBus Bus { get; } = new();

    public OutsideWorld Outside { get; } = new();

    /// <summary>
    /// Flags that are off. Change it before the member it should hold for makes their first request.
    /// </summary>
    public HashSet<string> Off { get; } = [];

    /// <summary>
    /// A visitor's client.
    /// </summary>
    public HttpClient Visitor { get; private set; } = null!;

    /// <summary>
    /// The service's configuration: one admin, the test provider selling at its own prices in Germany, a key to
    /// encrypt saved secrets with, and one affiliate program. A class that needs another start overrides it.
    /// </summary>
    protected virtual Dictionary<string, string?> Settings() => new()
    {
        ["Admin:Users:0"] = AdminUsername,
        ["Payments:Provider"] = TestPaymentProvider.ProviderName,
        ["Payments:ReturnUrl"] = "/plans",
        ["Payments:Test:WebhookSecret"] = TestWebhookSecret,
        ["Payments:SettingsKey"] = "a-settings-key-of-the-deployment",
        ["Payments:Stripe:ApiBase"] = OutsideWorld.Stripe,
        ["Payments:Polar:ApiBase"] = OutsideWorld.Polar,
        ["Payments:Prices:0:Region"] = "DE",
        ["Payments:Prices:0:Currency"] = "EUR",
        ["Payments:Prices:0:PlusMonth"] = "2.49",
        ["Payments:Prices:0:PlusYear"] = "24.99",
        ["Payments:Prices:0:FamilyMonth"] = "4.49",
        ["Payments:Prices:0:FamilyYear"] = "44.99",
        ["Financials:PaymentFeePercent"] = "2.9",
        ["Financials:PaymentFeeFixed"] = "0.3",
        ["Affiliates:Programs:0:Name"] = "configured-prime",
        ["Affiliates:Programs:0:Services:0"] = "Prime Video",
        ["Affiliates:Programs:0:Template"] = "https://prime.example/track?u={url}&sub={click}",
        ["Affiliates:Programs:0:PostbackKey"] = "the-configured-programs-key",
        ["Affiliates:Programs:0:Currency"] = "GBP",
    };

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
        builder.Configuration.AddInMemoryCollection(Settings());

        builder.Services.AddDbContext<FinancialsContext>(options => options.UseNpgsql(connectionString));
        builder.Services.AddMemoryCache();
        builder.Services.AddSingleton<TimeProvider>(Time);
        builder.Services.AddSingleton<TvTracker.EventBus.IEventBus>(Bus);
        // The outbox alone, without the jobs that send it on and clear it out.
        builder.Services.AddScoped<IIntegrationEventOutbox, IntegrationEventOutbox<FinancialsContext>>();

        builder.Services.AddOpenFeature(openFeature => openFeature.AddInMemoryProvider(_ => Flags()));
        builder.Services.AddScoped<CachedFlags>();

        builder.Services.AddTestSignIn();
        builder.Services.AddClientRateLimiting(builder.Configuration);

        // As Program.cs has them, less the jobs that run on a timer.
        builder.Services.AddOptions<FinancialOptions>().Bind(builder.Configuration.GetSection("Financials"));
        builder.Services.AddOptions<PaymentOptions>().Bind(builder.Configuration.GetSection("Payments"));
        builder.Services.AddSingleton<SettingsCipher>();
        builder.Services.AddSingleton<EffectivePaymentOptions>();
        builder.Services.AddSingleton<IOptions<PaymentOptions>>(sp => sp.GetRequiredService<EffectivePaymentOptions>());
        builder.Services.AddSingleton<IPaymentProvider, TestPaymentProvider>();
        builder.Services.AddHttpClient<StripePaymentProvider>(http => http.BaseAddress = new Uri(OutsideWorld.Stripe))
            .ConfigurePrimaryHttpMessageHandler(() => new OutsideWorld.Handler(Outside));
        builder.Services.AddTransient<IPaymentProvider>(sp => sp.GetRequiredService<StripePaymentProvider>());
        builder.Services.AddHttpClient<PolarPaymentProvider>(http => http.BaseAddress = new Uri(OutsideWorld.Polar))
            .ConfigurePrimaryHttpMessageHandler(() => new OutsideWorld.Handler(Outside));
        builder.Services.AddTransient<IPaymentProvider>(sp => sp.GetRequiredService<PolarPaymentProvider>());
        builder.Services.AddSingleton<GooglePlayAccess>();
        builder.Services.AddHttpClient(GooglePlayAccess.Client).ConfigurePrimaryHttpMessageHandler(() => new OutsideWorld.Handler(Outside));
        builder.Services.AddHttpClient<GooglePlayClient>(http => http.BaseAddress = new Uri(OutsideWorld.Google))
            .ConfigurePrimaryHttpMessageHandler(() => new OutsideWorld.Handler(Outside));
        builder.Services.AddTransient<IPaymentProvider, GooglePlayPaymentProvider>();
        builder.Services.AddScoped<GooglePlayPurchases>();
        builder.Services.AddScoped<PaymentProviders>();
        builder.Services.AddScoped<SubscriptionLedger>();

        builder.Services.Configure<AffiliateOptions>(builder.Configuration.GetSection("Affiliates"));
        builder.Services.AddScoped<AffiliatePrograms>();
        builder.Services.AddScoped<OutboundClickedHandler>();

        builder.Services.AddHttpClient(Members.Client, http => http.BaseAddress = new Uri(OutsideWorld.Identity))
            .ConfigurePrimaryHttpMessageHandler(() => new OutsideWorld.Handler(Outside));
        builder.Services.AddSingleton<Members>();
        builder.Services.AddProblemDetails();

        app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapFinancialsApi();
        app.MapRevenueApi();
        app.MapPaymentsApi();
        app.MapPaymentSettingsApi();
        app.MapAffiliateApi();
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
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// The service's own services, for a test that runs one of its jobs by hand.
    /// </summary>
    public IServiceProvider Services => app!.Services;

    /// <summary>
    /// A context of its own, for a test to fill the database with or read it back.
    /// </summary>
    public FinancialsContext Context() => new(new DbContextOptionsBuilder<FinancialsContext>().UseNpgsql(connectionString).Options);

    /// <summary>
    /// A client whose requests are the member's.
    /// </summary>
    public HttpClient ClientFor(string userId, string? name = null) => app!.GetTestClient().SignedInAs(userId, name);

    /// <summary>
    /// A client signed in as the app's admin: a new account each time, so a flag's answer isn't one kept for an earlier test.
    /// </summary>
    public HttpClient Admin(string? userId = null) => app!.GetTestClient().SignedInAs(userId ?? $"admin-{Guid.NewGuid():N}", "The Admin", AdminUsername);

    /// <summary>
    /// Brings the payment settings in force in line with the database, as the service's refresher does every minute.
    /// </summary>
    public async Task ReloadPaymentSettingsAsync()
    {
        await using var db = Context();
        await app!.Services.GetRequiredService<EffectivePaymentOptions>().ReloadAsync(db, Ct);
    }

    /// <summary>
    /// Forgets the affiliate programs the service keeps for a few seconds, as when that time has passed.
    /// </summary>
    public void ForgetAffiliatePrograms() => app!.Services.GetRequiredService<IMemoryCache>().Remove(nameof(AffiliatePrograms));

    /// <summary>
    /// A click as Catalog.API reports it, delivered to the service's own handler.
    /// </summary>
    public async Task DeliverAsync(OutboundClickedIntegrationEvent click)
    {
        await using var scope = app!.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OutboundClickedHandler>().HandleAsync(click, Ct);
    }

    /// <summary>
    /// A click on a where-to-watch link, made at the clock's time less <paramref name="ago"/> and kept as the service
    /// keeps one. Its id says when it was made, as Catalog.API's do.
    /// </summary>
    public async Task<Guid> ClickAsync(string? program, string service = "Netflix", TimeSpan? ago = null, Guid? showId = null, string title = "Harbour Lights",
        string surface = OutboundSurfaces.WatchNow, string plan = "free")
    {
        var at = Time.GetUtcNow() - (ago ?? TimeSpan.FromHours(1));
        var id = Guid.CreateVersion7(at);
        await DeliverAsync(new OutboundClickedIntegrationEvent(id, showId ?? Guid.NewGuid(), title, service, "stream", "show", "US", surface, plan, program, at));
        return id;
    }

    /// <summary>
    /// A webhook from the test provider, signed as its page signs them at the clock's time.
    /// </summary>
    public async Task<HttpResponseMessage> TestWebhookAsync(string body, string? secret = TestWebhookSecret, string provider = TestPaymentProvider.ProviderName)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/payments/webhooks/{provider}") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (secret is not null)
        {
            request.Headers.Add(PaymentSignature.Header, PaymentSignature.Sign(body, secret, Time.GetUtcNow()));
        }
        return await Visitor.SendAsync(request, Ct);
    }

    /// <summary>
    /// What a GET answers the client, read as <typeparamref name="T"/>; fails the test unless the answer is a success.
    /// </summary>
    public static async Task<T> GetAsync<T>(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url, Ct);
        Assert.True(response.IsSuccessStatusCode, $"GET {url} answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    /// <summary>
    /// What a successful answer holds, read as <typeparamref name="T"/>; fails the test unless it is one.
    /// </summary>
    public static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"Answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    /// <summary>
    /// The one reason a refusal (400, as problem details) gives under <paramref name="field"/>.
    /// </summary>
    public static async Task<string> ProblemAsync(HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonObject>(Ct);
        return Assert.Single(problem!["errors"]![field]!.AsArray())!.GetValue<string>();
    }

    private Dictionary<string, Flag> Flags()
    {
        var flags = TestApi.AllFlagsOn();
        var variants = new Dictionary<string, bool> { ["on"] = true, ["off"] = false };
        foreach (var flag in flags.Keys.ToList())
        {
            flags[flag] = new Flag<bool>(variants, "on", _ => Off.Contains(flag) ? "off" : "on");
        }
        return flags;
    }
}

/// <summary>
/// The service where configuration names Stripe and has none of its keys, on a site with a public address: plans
/// aren't sold until an admin enters the keys on the Financials page.
/// </summary>
public sealed class StripeWithoutKeysApp(PostgresServer server) : FinancialsApp(server)
{
    public const string Site = "https://couch.example";

    protected override Dictionary<string, string?> Settings()
    {
        var settings = base.Settings();
        settings["Payments:Provider"] = StripePaymentProvider.ProviderName;
        settings["Payments:ReturnUrl"] = Site + "/plans";
        return settings;
    }
}

/// <summary>
/// The service where the Android app sells through Google Play: Play's package, a service account's key and the token
/// its notifications carry are set, and Play itself is <see cref="OutsideWorld"/>.
/// </summary>
public sealed class GooglePlayApp(PostgresServer server) : FinancialsApp(server)
{
    public const string Package = "com.tvtracker.mobile";
    public const string NotificationToken = "what-plays-notifications-carry";
    public const string ServiceAccount = "billing@couch.iam.gserviceaccount.test";

    private static readonly string Key = System.Text.Json.JsonSerializer.Serialize(new
    {
        type = "service_account",
        client_email = ServiceAccount,
        private_key = System.Security.Cryptography.RSA.Create(2048).ExportPkcs8PrivateKeyPem()
    });

    protected override Dictionary<string, string?> Settings()
    {
        var settings = base.Settings();
        settings["Payments:GooglePlay:PackageName"] = Package;
        settings["Payments:GooglePlay:ServiceAccountJson"] = Key;
        settings["Payments:GooglePlay:NotificationToken"] = NotificationToken;
        settings["Payments:GooglePlay:ApiBase"] = OutsideWorld.Google;
        settings["Payments:GooglePlay:TokenUri"] = OutsideWorld.Google + "token";
        return settings;
    }
}

/// <summary>
/// The service as it runs in development, with the affiliate test network: test programs work.
/// </summary>
public sealed class TestNetworkApp(PostgresServer server) : FinancialsApp(server)
{
    public const string NetworkKey = "the-test-networks-key";

    protected override Dictionary<string, string?> Settings()
    {
        var settings = base.Settings();
        settings["Affiliates:TestNetwork:Url"] = "http://localhost:5173/";
        settings["Affiliates:TestNetwork:Key"] = NetworkKey;
        return settings;
    }
}

/// <summary>
/// Everything Financials calls over HTTP: Identity for a buyer's region and the accounts, and Stripe. Each request is
/// kept, with who it was sent as and what it carried.
/// </summary>
public sealed class OutsideWorld
{
    public const string Identity = "http://identity.test/";
    public const string Stripe = "http://stripe.test/";
    public const string Polar = "http://polar.test/";
    public const string Google = "http://google.test/";

    /// <summary>
    /// The access token Google gives the service account.
    /// </summary>
    public const string GoogleAccessToken = "an-access-token-from-google";

    /// <summary>
    /// What Play says of each purchase, as JSON, by its token; one it has no entry for it doesn't know (404).
    /// </summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, string> PlayPurchases { get; } = new();

    /// <summary>
    /// Google answers with an error.
    /// </summary>
    public bool GoogleDown { get; set; }

    /// <summary>
    /// Play's list of the app's subscription products (<c>monetization.subscriptions.list</c>), as JSON.
    /// </summary>
    public string PlayProducts { get; set; } = """{"subscriptions":[]}""";

    /// <param name="Authorization">The whole header; null without one.</param>
    /// <param name="Body">The content as text; empty when there was none.</param>
    public sealed record Request(HttpMethod Method, Uri Url, string? Authorization, string Body);

    private readonly List<Request> asked = [];

    /// <summary>
    /// The region Identity gives for whoever asks; null for a profile that names none.
    /// </summary>
    public string? Region { get; set; } = "DE";

    /// <summary>
    /// Identity answers with an error.
    /// </summary>
    public bool IdentityDown { get; set; }

    /// <summary>
    /// Stripe answers with an error.
    /// </summary>
    public bool StripeDown { get; set; }

    /// <summary>
    /// What Identity says of the accounts, as JSON.
    /// </summary>
    public string Accounts { get; set; } = """{"accounts":0,"onPaidPlan":0,"newAccounts":[]}""";

    /// <summary>
    /// Every request so far, in order.
    /// </summary>
    public IReadOnlyList<Request> Asked
    {
        get
        {
            lock (asked)
            {
                return [.. asked];
            }
        }
    }

    private HttpResponseMessage Answer(Request request)
    {
        lock (asked)
        {
            asked.Add(request);
        }
        var url = request.Url.AbsoluteUri;
        if (url.StartsWith(Identity, StringComparison.Ordinal))
        {
            return IdentityDown ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : request.Url.AbsolutePath.EndsWith("/profile", StringComparison.Ordinal) ? Json(new JsonObject { ["region"] = Region }.ToJsonString())
                : Json(Accounts);
        }
        if (url.StartsWith(Stripe, StringComparison.Ordinal))
        {
            return StripeDown ? Json("""{"error":{"message":"Stripe is having a moment."}}""", HttpStatusCode.InternalServerError)
                : Json("""{"id":"cs_test_1","url":"https://checkout.stripe.test/c/pay/cs_test_1"}""");
        }
        if (url.StartsWith(Google, StringComparison.Ordinal))
        {
            if (GoogleDown)
            {
                return Json("""{"error":{"message":"Backend error."}}""", HttpStatusCode.ServiceUnavailable);
            }
            if (request.Url.AbsolutePath == "/token")
            {
                return Json($$"""{"access_token":"{{GoogleAccessToken}}","expires_in":3600,"token_type":"Bearer"}""");
            }
            if (request.Method == HttpMethod.Post)
            {
                return Json("{}");
            }
            if (request.Url.AbsolutePath.EndsWith("/subscriptions", StringComparison.Ordinal))
            {
                return Json(PlayProducts);
            }
            return PlayPurchases.TryGetValue(Uri.UnescapeDataString(request.Url.Segments[^1]), out var purchase)
                ? Json(purchase)
                : Json("""{"error":{"message":"The purchase token was not found."}}""", HttpStatusCode.NotFound);
        }
        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public sealed class Handler(OutsideWorld world) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            world.Answer(new Request(request.Method, request.RequestUri!, request.Headers.Authorization?.ToString(),
                request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)));
    }
}
