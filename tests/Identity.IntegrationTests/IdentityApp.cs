using System.Net;
using System.Net.Http.Json;
using System.Text;
using Identity.API.Apis;
using Identity.API.Services;
using Identity.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using OpenFeature;
using OpenFeature.Hosting.Providers.Memory;
using TvTracker;
using TvTracker.Persistence;
using TvTracker.Tests;

namespace Identity.IntegrationTests;

/// <summary>
/// Identity.API's endpoints on an in-memory server, for one test class: the routes as the service maps them, with
/// their sign-in rules, flag gates and rate limits, over a real identity database of the class's own. What stands in
/// for the rest of the service's surroundings:
/// <list type="bullet">
/// <item><b>Sign-in:</b> <see cref="TestSignIn"/>: a request is the member's its headers name. The app's admin is
/// <see cref="Admin"/>, by their role.</item>
/// <item><b>Flags:</b> every flag is on. The flags page's files are in <see cref="FlagsDirectory"/>.</item>
/// <item><b>Keycloak:</b> <see cref="Outside"/> answers its admin API and keeps what was asked of it.</item>
/// <item><b>The other services</b> (asked for a member's data on export): <see cref="Outside"/> again.</item>
/// <item><b>The clock:</b> <see cref="Time"/>, which starts at <see cref="Now"/>.</item>
/// <item><b>The event bus:</b> <see cref="Bus"/>, a list.</item>
/// </list>
/// </summary>
public sealed class IdentityApp(PostgresServer server) : IAsyncLifetime
{
    public const string AdminUsername = "site-admin";

    public static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private string connectionString = "";
    private WebApplication? app;

    public FakeTimeProvider Time { get; } = new(Now);

    public RecordingEventBus Bus { get; } = new();

    public OutsideWorld Outside { get; } = new();

    /// <summary>
    /// Where the flags page reads flagd.json and writes its overrides; a folder of this class's own.
    /// </summary>
    public string FlagsDirectory { get; } = Directory.CreateTempSubdirectory("identity-flags-").FullName;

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
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:Url"] = OutsideWorld.Keycloak,
            ["Identity:AdminClientSecret"] = "not-a-secret",
            ["Flags:Directory"] = FlagsDirectory,
        });

        builder.Services.AddDbContext<IdentityContext>(options => options.UseNpgsql(connectionString));
        builder.Services.AddMemoryCache();
        builder.Services.AddSingleton<TimeProvider>(Time);
        builder.Services.AddSingleton<TvTracker.EventBus.IEventBus>(Bus);
        // The outbox alone, without the jobs that send it on and clear it out.
        builder.Services.AddScoped<IIntegrationEventOutbox, IntegrationEventOutbox<IdentityContext>>();

        builder.Services.AddOpenFeature(openFeature => openFeature.AddInMemoryProvider(_ => TestApi.AllFlagsOn()));
        builder.Services.AddScoped<CachedFlags>();

        builder.Services.AddTestSignIn();
        builder.Services.AddClientRateLimiting(builder.Configuration);

        builder.Services.AddHttpClient<KeycloakAdminClient>().ConfigurePrimaryHttpMessageHandler(() => new OutsideWorld.Handler(Outside));
        // The fetcher as the service has it, but for the network: its own checks of an address still run.
        builder.Services.AddAvatarFetcher().ConfigurePrimaryHttpMessageHandler(() => new OutsideWorld.Handler(Outside));
        foreach (var source in ProfileApi.ExportSources)
        {
            builder.Services.AddHttpClient(source, client => client.BaseAddress = new Uri($"http://{source}.test/"))
                .ConfigurePrimaryHttpMessageHandler(() => new OutsideWorld.Handler(Outside));
        }
        builder.Services.AddProblemDetails();

        app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.UseErasedMemberCheck<IdentityContext>();
        app.MapProfileApi();
        app.MapFlagsApi();
        app.MapPlansApi();
        app.MapBrandingApi();
        app.MapFamilyApi();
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
        try
        {
            Directory.Delete(FlagsDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A temporary folder left behind is the system's to clear.
        }
    }

    /// <summary>
    /// A context of its own, for a test to fill the database with or read it back.
    /// </summary>
    public IdentityContext Context() => new(new DbContextOptionsBuilder<IdentityContext>().UseNpgsql(connectionString).Options);

    /// <summary>
    /// A client whose requests are the member's, with the name and email their token would carry.
    /// </summary>
    public HttpClient ClientFor(string userId, string? name = null, string? email = null, bool? emailVerified = null) =>
        app!.GetTestClient().SignedInAs(userId, name, email: email, emailVerified: emailVerified);

    /// <summary>
    /// A client signed in as the app's admin.
    /// </summary>
    public HttpClient Admin(string userId = "admin-user") =>
        app!.GetTestClient().SignedInAs(userId, "The Admin", AdminUsername, role: AppAdmins.AdminRole);

    /// <summary>
    /// The service's own services, for a test to run one of its jobs with.
    /// </summary>
    public IServiceProvider Services => app!.Services;

    /// <summary>
    /// What a GET answers the client, read as <typeparamref name="T"/>; fails the test unless the answer is a success.
    /// </summary>
    public static async Task<T> GetAsync<T>(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url, Ct);
        Assert.True(response.IsSuccessStatusCode, $"GET {url} answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }
}

/// <summary>
/// Everything Identity calls over HTTP: Keycloak's admin API, the other services' exports and the sites members'
/// pictures are fetched from. Each request is kept; Keycloak gives a token and does as asked, a service answers an
/// export with its own name unless it is in <see cref="Down"/>, and an address in <see cref="Pictures"/> answers as set.
/// </summary>
public sealed class OutsideWorld
{
    public const string Keycloak = "http://keycloak.test";

    private readonly List<(HttpMethod Method, Uri Url)> asked = [];

    /// <summary>
    /// What answers with an error: "keycloak", or a service by the export's name for it ("catalog", "social", …).
    /// </summary>
    public HashSet<string> Down { get; } = [];

    /// <summary>
    /// What the web answers at an address (as <c>Uri.AbsoluteUri</c> gives it), for the fetching of a member's picture.
    /// </summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, Func<HttpResponseMessage>> Pictures { get; } = new();

    /// <summary>
    /// Puts a picture on the web at an address, called the kind given.
    /// </summary>
    public void Serve(string address, byte[] bytes, string contentType = "image/png") =>
        Pictures[address] = () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(bytes) { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType) } }
        };

    /// <summary>
    /// Every request so far, in order.
    /// </summary>
    public IReadOnlyList<(HttpMethod Method, Uri Url)> Asked
    {
        get
        {
            lock (asked)
            {
                return [.. asked];
            }
        }
    }

    private HttpResponseMessage Answer(HttpRequestMessage request)
    {
        var url = request.RequestUri!;
        lock (asked)
        {
            asked.Add((request.Method, url));
        }
        if (Pictures.TryGetValue(url.AbsoluteUri, out var picture))
        {
            return picture();
        }
        if (url.AbsoluteUri.StartsWith(Keycloak, StringComparison.Ordinal))
        {
            if (Down.Contains("keycloak"))
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }
            return url.AbsolutePath.EndsWith("/token", StringComparison.Ordinal)
                ? Json("""{"access_token":"a-token"}""")
                : new HttpResponseMessage(HttpStatusCode.NoContent);
        }
        var service = url.Host.Split('.')[0];
        return Down.Contains(service) ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Json($$"""{"from":"{{service}}"}""");
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public sealed class Handler(OutsideWorld world) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(world.Answer(request));
    }
}
