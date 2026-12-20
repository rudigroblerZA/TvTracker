using System.Diagnostics;
using System.Text.Json;
using TvTracker.OpsPortal;

// tvtracker-ops: a management page for a developer's own machine. It asks each service whether it is up and what its
// alerts last found, and shows Catalog.API's ops figures, the accounts and the money, without the web app running. Nobody signs in, so it listens on this machine only
// (Properties/launchSettings.json) and is never deployed: the admins' dashboard is the web app's /ops.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHttpClient(Probe.Client, client => client.Timeout = TimeSpan.FromSeconds(3));
// The catalog gathers its figures from several places; a cold one takes a while.
builder.Services.AddHttpClient(Catalog.Client, client => client.Timeout = TimeSpan.FromSeconds(30));

var app = builder.Build();
var services = ServiceList.From(app.Configuration);
Uri Of(string name) => services.Single(s => s.Name == name).Url;
var catalog = Of(ServiceList.CatalogApi);

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/services", async (IHttpClientFactory clients, CancellationToken ct) =>
    await Task.WhenAll(services.Select(service => Probe.AskAsync(clients.CreateClient(Probe.Client), service, ct))));

// The accounts are Identity's and the money Financials': each answers its last 30 days in Development, with no sign-in.
// Either is null when its service doesn't answer.
app.MapGet("/api/business", async (IHttpClientFactory clients, CancellationToken ct) =>
{
    var client = clients.CreateClient(Probe.Client);
    var accounts = Probe.JsonAsync(client, new Uri(Of(ServiceList.IdentityApi), "ops/stats"), ct);
    var money = Probe.JsonAsync(client, new Uri(Of(ServiceList.FinancialsApi), "ops/stats"), ct);
    return new { Accounts = await accounts, Money = await money };
});

// Catalog.API's own dashboard, its figures and its replay button, at the addresses the page asks for them by. They
// exist on Catalog.API in Development only, where they need no sign-in.
app.MapGet("/ops", (IHttpClientFactory clients, HttpContext http) => Catalog.ForwardAsync(clients, catalog, HttpMethod.Get, "ops", http));
app.MapGet("/ops/stats", (IHttpClientFactory clients, HttpContext http) => Catalog.ForwardAsync(clients, catalog, HttpMethod.Get, "ops/stats", http));
app.MapPost("/ops/dead-letters/replay", (IHttpClientFactory clients, HttpContext http) =>
    http.Request.Headers["X-Ops-Action"] == "replay"
        ? Catalog.ForwardAsync(clients, catalog, HttpMethod.Post, "ops/dead-letters/replay", http)
        : Task.FromResult(Results.BadRequest()));

app.Run();

namespace TvTracker.OpsPortal
{
    public sealed record Service(string Name, Uri Url);

    /// <param name="Status">What the service's /health said (Healthy, Degraded, Unhealthy), or "Down" when it didn't answer.</param>
    /// <param name="Alerts">The service's alerts and what each last found (its Development-only /ops/alerts); null when
    /// it didn't say, empty when it checks none.</param>
    public sealed record ServiceStatus(string Name, string Url, string Status, long Milliseconds, JsonElement? Alerts);

    public static class ServiceList
    {
        public const string CatalogApi = "catalog-api";
        public const string IdentityApi = "identity-api";
        public const string FinancialsApi = "financials-api";

        /// <summary>
        /// The services by the names the AppHost gives them, at the ports their launch profiles use (the AppHost keeps
        /// those). Another address is set as <c>Services:{name}</c>, e.g. <c>--Services:catalog-api=http://localhost:6002</c>.
        /// </summary>
        private static readonly (string Name, int Port)[] Defaults =
        [
            (IdentityApi, 5101), (CatalogApi, 5102), ("catalog-sync", 5107), ("analytics-api", 5109), ("analytics-worker", 5108),
            ("social-api", 5111), ("notifications-api", 5106), (FinancialsApi, 5115), ("mobile-bff", 5110), ("webapp", 5120)
        ];

        public static IReadOnlyList<Service> From(IConfiguration configuration) =>
            [.. Defaults.Select(d => new Service(d.Name, new Uri((configuration[$"Services:{d.Name}"] ?? $"http://localhost:{d.Port}").TrimEnd('/') + "/")))];
    }

    public static class Probe
    {
        public const string Client = "probe";

        public static async Task<ServiceStatus> AskAsync(HttpClient client, Service service, CancellationToken ct)
        {
            var alerts = JsonAsync(client, new Uri(service.Url, "ops/alerts"), ct);
            var clock = Stopwatch.StartNew();
            string status;
            try
            {
                // A service that isn't ready answers 503 with its status as the body, like one that is.
                using var response = await client.GetAsync(new Uri(service.Url, "health"), ct);
                var said = (await response.Content.ReadAsStringAsync(ct)).Trim();
                status = said is "Healthy" or "Degraded" or "Unhealthy" ? said : $"HTTP {(int)response.StatusCode}";
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                status = "Down";
            }
            var took = clock.ElapsedMilliseconds;
            return new ServiceStatus(service.Name, service.Url.ToString(), status, took, await alerts);
        }

        /// <summary>
        /// The JSON at an address, or null when nothing answers there, it answers something else (a service that isn't
        /// in Development answers 404) or what it answers isn't JSON.
        /// </summary>
        public static async Task<JsonElement?> JsonAsync(HttpClient client, Uri address, CancellationToken ct)
        {
            try
            {
                using var response = await client.GetAsync(address, ct);
                return response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType == "application/json"
                    ? await JsonSerializer.DeserializeAsync<JsonElement>(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct)
                    : null;
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                return null;
            }
        }
    }

    public static class Catalog
    {
        public const string Client = "catalog";

        /// <summary>
        /// Catalog.API's answer passed on as it came; 502 when it can't be reached.
        /// </summary>
        public static async Task<IResult> ForwardAsync(IHttpClientFactory clients, Uri catalog, HttpMethod method, string path, HttpContext http)
        {
            using var request = new HttpRequestMessage(method, new Uri(catalog, path));
            try
            {
                using var response = await clients.CreateClient(Client).SendAsync(request, http.RequestAborted);
                http.Response.Headers.CacheControl = "no-store";
                http.Response.StatusCode = (int)response.StatusCode;
                http.Response.ContentType = response.Content.Headers.ContentType?.ToString();
                await response.Content.CopyToAsync(http.Response.Body, http.RequestAborted);
                return Results.Empty;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !http.RequestAborted.IsCancellationRequested)
            {
                return Results.Problem($"Catalog.API at {catalog} didn't answer. Is the AppHost running?", statusCode: StatusCodes.Status502BadGateway);
            }
        }
    }
}
