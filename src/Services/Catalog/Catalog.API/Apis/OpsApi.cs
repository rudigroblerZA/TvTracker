using System.Security.Claims;
using System.Text.Json;
using Catalog.API.Services;
using Catalog.Data;
using Catalog.Embeddings;
using Microsoft.AspNetCore.Http.HttpResults;
using OpenFeature;
using TvTracker;
using TvTracker.EventBus.RabbitMQ;

namespace Catalog.API.Apis;

/// <summary>
/// A developer dashboard at /ops: what the catalog holds, how much of it is indexed for semantic search, the background
/// backfills, nanogenres and universes, what Analytics has computed, the feature flags, the busiest actors, and the bulk
/// import job. It refreshes itself every 10 seconds.
/// <list type="bullet">
/// <item><b>In Development,</b> at /ops with no sign-in (<see cref="MapOpsApi"/>). Not mapped anywhere else: the mobile
/// gateway forwards /catalog/** here.</item>
/// <item><b>For app admins, in any environment,</b> the same page and figures under /api/v1/ops
/// (<see cref="MapAdminOpsApi"/>). The web app serves them at its own /ops with the admin's sign-in, which is where
/// the settings page's link goes; the page asks for its figures by relative address, so it works at either.</item>
/// </list>
/// The catalog's own figures are gathered in OpsApi.CatalogStats.cs; the shapes of the answer are in OpsDtos.cs.
/// </summary>
public static partial class OpsApi
{
    public static void MapOpsApi(this IEndpointRouteBuilder app)
    {
        app.MapGet("/ops", (Branding brand) => Results.Text(OpsPage.Html(brand), "text/html; charset=utf-8")).ExcludeFromDescription();
        app.MapGet("/ops/stats", GetStatsAsync);
        // The dashboard's own replay button; unsigned like the page, so Development only with it. It needs the page's
        // header: a cross-site form or no-cors fetch can't send one, so another page open in the browser can't replay.
        app.MapPost("/ops/dead-letters/replay", async Task<Results<Ok<IReadOnlyDictionary<string, int>>, BadRequest, ProblemHttpResult>> (
                HttpRequest request, RabbitMQEventBus bus, ILogger<OpsStats> logger, CancellationToken ct) =>
            request.Headers[OpsHeader] != "replay"
                ? TypedResults.BadRequest()
                : await ReplayAsync(bus, MaxReplay, logger, ct) is { } replayed ? TypedResults.Ok(replayed) : BrokerDown()).ExcludeFromDescription();
    }

    /// <summary>
    /// The page and its figures for app admins (<c>Admin:Users</c>); 404 for anyone else, as if they weren't there. The
    /// replay button's call is <see cref="MapDeadLettersApi"/>.
    /// </summary>
    public static void MapAdminOpsApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1/ops").RequireAuthorization().RequireAppAdmin();
        api.MapGet("/page", (Branding brand) => Results.Text(OpsPage.Html(brand, fromSettings: true), "text/html; charset=utf-8")).ExcludeFromDescription();
        api.MapGet("/stats", GetStatsAsync);
    }

    /// <summary>
    /// The header the dashboard sends with its replay.
    /// </summary>
    private const string OpsHeader = "X-Ops-Action";

    /// <summary>
    /// Dead letters sent back per replay call; more than this is a reason to look at why before sending the rest.
    /// </summary>
    private const int MaxReplay = 500;

    /// <summary>
    /// Sends dead letters back to the queue each came from (<see cref="RabbitMQEventBus.ReplayDeadLettersAsync"/>), for app
    /// admins (<c>Admin:Users</c>) in any environment; 404 for anyone else, as the affiliate report.
    /// </summary>
    public static void MapDeadLettersApi(this IEndpointRouteBuilder app) =>
        app.MapPost("/api/v1/ops/dead-letters/replay", ReplayDeadLettersAsync).RequireAuthorization();

    private static async Task<Results<Ok<IReadOnlyDictionary<string, int>>, NotFound, ProblemHttpResult>> ReplayDeadLettersAsync(
        ClaimsPrincipal user, IConfiguration config, RabbitMQEventBus bus, ILogger<OpsStats> logger, int? max, CancellationToken ct)
    {
        if (!AppAdmins.Is(user, config))
        {
            return TypedResults.NotFound();
        }
        return await ReplayAsync(bus, Math.Clamp(max ?? MaxReplay, 1, MaxReplay), logger, ct) is { } replayed ? TypedResults.Ok(replayed) : BrokerDown();
    }

    /// <summary>
    /// The replay's counts, or null when the broker couldn't be reached or dropped the connection part-way: letters
    /// not yet sent back stay dead letters, so asking again is safe. Only the broker's own failures count as that; any
    /// other error (a letter the replay can't read, a bug) is left to fail as itself, so it isn't taken for an outage.
    /// </summary>
    private static async Task<IReadOnlyDictionary<string, int>?> ReplayAsync(RabbitMQEventBus bus, int max, ILogger logger, CancellationToken ct)
    {
        try
        {
            return await bus.ReplayDeadLettersAsync(max, ct);
        }
        catch (Exception ex) when (IsBrokerFailure(ex) && !ct.IsCancellationRequested)
        {
            ReplayFailed(logger, ex);
            return null;
        }
    }

    // What RabbitMQ's client throws when the broker is down, closes the connection or doesn't answer in time: its own
    // exceptions, the socket's, and a wait that ran out.
    private static bool IsBrokerFailure(Exception ex) =>
        ex is RabbitMQ.Client.Exceptions.RabbitMQClientException or IOException or System.Net.Sockets.SocketException
            or TimeoutException or OperationCanceledException;

    private static ProblemHttpResult BrokerDown() =>
        TypedResults.Problem("The event broker can't be reached right now; try again in a moment.", statusCode: StatusCodes.Status503ServiceUnavailable);

    private static async Task<OpsStats> GetStatsAsync(
        CatalogContext db, EmbeddingModel model, Universes universes, IFeatureClient features, IHttpClientFactory httpFactory, TimeProvider time,
        RabbitMQEventBus bus, ILogger<OpsStats> logger, CancellationToken ct)
    {
        var now = time.GetUtcNow();

        // The other services' sections are optional: if one is down the page shows the rest.
        var analytics = FetchAsync(httpFactory, "analytics", "api/v1/ops/stats", logger, ct);
        var deadLetters = CountDeadLettersAsync(bus, logger, ct);
        var bulkImport = FetchAsync(httpFactory, "catalog-sync", "api/v1/imports/bulk/current", logger, ct);
        var tvmaze = FetchAsync(httpFactory, "catalog-sync", "api/v1/imports/tvmaze", logger, ct);
        var catalog = await GetCatalogStatsAsync(db, model.Id, universes, features, now, ct);

        return new OpsStats(now.UtcDateTime, catalog, await analytics, await bulkImport, await tvmaze, await deadLetters);
    }

    /// <summary>
    /// The dead-letter depth, started with the other sections and given 2 s: with RabbitMQ down, connecting would
    /// otherwise hold the bus's connection lock (and the crossover publishes behind it) for the whole connect timeout.
    /// </summary>
    private static async Task<uint?> CountDeadLettersAsync(RabbitMQEventBus bus, ILogger logger, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            return await bus.DeadLetterCountAsync(timeout.Token);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            DeadLetterCountFailed(logger, ex);
            return null;
        }
    }

    /// <summary>
    /// The JSON another service returns, or null when it's down, slow, or has nothing (404).
    /// </summary>
    private static async Task<JsonElement?> FetchAsync(
        IHttpClientFactory httpFactory, string client, string path, ILogger logger, CancellationToken ct)
    {
        try
        {
            using var response = await httpFactory.CreateClient(client).GetAsync(path, ct);
            return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<JsonElement>(ct) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            ClientUnavailable(logger, ex, client);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't replay dead letters")]
    private static partial void ReplayFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Couldn't count dead letters")]
    private static partial void DeadLetterCountFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Ops dashboard: {Client} unavailable")]
    private static partial void ClientUnavailable(ILogger logger, Exception exception, string client);
}
