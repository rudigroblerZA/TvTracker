using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;

namespace TvTracker.OpsPortal;

/// <summary>
/// The portal's services and endpoints, apart from Program.cs so a test can run them on an in-memory server.
/// </summary>
public static class Portal
{
    public static IServiceCollection AddPortal(this IServiceCollection services)
    {
        services.AddHttpClient(Probe.Client, client => client.Timeout = TimeSpan.FromSeconds(3));
        // The catalog gathers its figures from several places; a cold one takes a while.
        services.AddHttpClient(Catalog.Client, client => client.Timeout = TimeSpan.FromSeconds(30));
        return services;
    }

    public static void MapPortal(this WebApplication app)
    {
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
            http.Request.Headers[Catalog.ReplayHeader] == "replay"
                ? Catalog.ForwardAsync(clients, catalog, HttpMethod.Post, "ops/dead-letters/replay", http)
                : Task.FromResult(Results.BadRequest()));
    }
}

public sealed record Service(string Name, Uri Url);

/// <param name="Status">What the service's /health said (Healthy, Degraded, Unhealthy), or "Down" when it didn't answer.</param>
/// <param name="Alerts">The service's alerts and what each last found (its Development-only /ops/alerts); null when
/// it didn't say, empty when it checks none.</param>
/// <param name="Checks">Each of the service's health checks and what it found (its Development-only /ops/health), asked
/// for only when the service answered something other than Healthy; null otherwise, or when it didn't say.</param>
public sealed record ServiceStatus(string Name, string Url, string Status, long Milliseconds, JsonElement? Alerts, JsonElement? Checks);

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
        catch (Exception ex) when (NoAnswer(ex, ct))
        {
            status = "Down";
        }
        var took = clock.ElapsedMilliseconds;
        // Why it isn't healthy is a second run of its checks, so only a service that said so is asked.
        var checks = status is "Degraded" or "Unhealthy" ? await JsonAsync(client, new Uri(service.Url, "ops/health"), ct) : null;
        return new ServiceStatus(service.Name, service.Url.ToString(), status, took, await alerts, checks);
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
                ? await response.Content.ReadFromJsonAsync<JsonElement>(ct)
                : null;
        }
        catch (Exception ex) when (ex is JsonException || NoAnswer(ex, ct))
        {
            return null;
        }
    }

    /// <summary>
    /// Whether a call failed because nothing answered (refused, or not within the client's time), which is the service
    /// being down, and not because whoever asked the portal went away.
    /// </summary>
    public static bool NoAnswer(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested);
}

public static class Catalog
{
    public const string Client = "catalog";

    /// <summary>
    /// What the dashboard's replay button sends, and another site's page can't: Catalog.API asks for it too.
    /// </summary>
    public const string ReplayHeader = "X-Ops-Action";

    /// <summary>
    /// Catalog.API's answer passed on as it came, asked with the replay header when the page sent it; 502 when it
    /// can't be reached.
    /// </summary>
    public static async Task<IResult> ForwardAsync(IHttpClientFactory clients, Uri catalog, HttpMethod method, string path, HttpContext http)
    {
        using var request = new HttpRequestMessage(method, new Uri(catalog, path));
        if (http.Request.Headers.TryGetValue(ReplayHeader, out var action))
        {
            request.Headers.Add(ReplayHeader, action.ToArray());
        }
        try
        {
            using var response = await clients.CreateClient(Client).SendAsync(request, http.RequestAborted);
            http.Response.Headers.CacheControl = "no-store";
            http.Response.StatusCode = (int)response.StatusCode;
            http.Response.ContentType = response.Content.Headers.ContentType?.ToString();
            await response.Content.CopyToAsync(http.Response.Body, http.RequestAborted);
            return Results.Empty;
        }
        catch (Exception ex) when (Probe.NoAnswer(ex, http.RequestAborted))
        {
            return Results.Problem($"Catalog.API at {catalog} didn't answer. Is the AppHost running?", statusCode: StatusCodes.Status502BadGateway);
        }
    }
}
