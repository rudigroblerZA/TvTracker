using System.Diagnostics;
using TvTracker.OpsPortal;

// tvtracker-ops: a management page for a developer's own machine. It asks each service whether it is up and shows
// Catalog.API's ops figures, without the web app running. Nobody signs in, so it listens on this machine only
// (Properties/launchSettings.json) and is never deployed: the admins' dashboard is the web app's /ops.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHttpClient(Probe.Client, client => client.Timeout = TimeSpan.FromSeconds(3));
// The catalog gathers its figures from several places; a cold one takes a while.
builder.Services.AddHttpClient(Catalog.Client, client => client.Timeout = TimeSpan.FromSeconds(30));

var app = builder.Build();
var services = ServiceList.From(app.Configuration);
var catalog = services.Single(s => s.Name == ServiceList.CatalogApi).Url;

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/services", async (IHttpClientFactory clients, CancellationToken ct) =>
    await Task.WhenAll(services.Select(service => Probe.AskAsync(clients.CreateClient(Probe.Client), service, ct))));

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
    public sealed record ServiceStatus(string Name, string Url, string Status, long Milliseconds);

    public static class ServiceList
    {
        public const string CatalogApi = "catalog-api";

        /// <summary>
        /// The services by the names the AppHost gives them, at the ports their launch profiles use (the AppHost keeps
        /// those). Another address is set as <c>Services:{name}</c>, e.g. <c>--Services:catalog-api=http://localhost:6002</c>.
        /// </summary>
        private static readonly (string Name, int Port)[] Defaults =
        [
            ("identity-api", 5101), (CatalogApi, 5102), ("catalog-sync", 5107), ("analytics-api", 5109), ("analytics-worker", 5108),
            ("social-api", 5111), ("notifications-api", 5106), ("financials-api", 5115), ("mobile-bff", 5110), ("webapp", 5120)
        ];

        public static IReadOnlyList<Service> From(IConfiguration configuration) =>
            [.. Defaults.Select(d => new Service(d.Name, new Uri((configuration[$"Services:{d.Name}"] ?? $"http://localhost:{d.Port}").TrimEnd('/') + "/")))];
    }

    public static class Probe
    {
        public const string Client = "probe";

        public static async Task<ServiceStatus> AskAsync(HttpClient client, Service service, CancellationToken ct)
        {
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
            return new ServiceStatus(service.Name, service.Url.ToString(), status, clock.ElapsedMilliseconds);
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
