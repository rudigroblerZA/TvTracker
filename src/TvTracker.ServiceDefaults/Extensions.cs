using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using TvTracker;

namespace Microsoft.Extensions.Hosting;

/// <summary>
/// Shared setup for every service: OpenTelemetry, health checks, service discovery and HTTP resilience.
/// Based on the standard Aspire service defaults template.
/// </summary>
public static class Extensions
{
    private const string HealthEndpointPath = "/health";
    private const string AlivenessEndpointPath = "/alive";
    // Where the Development-only endpoints the ops portal reads are: these and each service's own (/ops/stats).
    private const string DevOpsPath = "/ops";
    private const string AlertsEndpointPath = DevOpsPath + "/alerts";
    private const string HealthChecksEndpointPath = DevOpsPath + "/health";

    public static TBuilder AddServiceDefaults<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.ConfigureOpenTelemetry();
        builder.AddDefaultHealthChecks();

        // Deployed, the console is what a log collector reads: one JSON object a line, with scopes, rather than the
        // coloured multi-line text that suits a terminal.
        if (!builder.Environment.IsDevelopment())
        {
            builder.Logging.AddJsonConsole(options =>
            {
                options.IncludeScopes = true;
                options.UseUtcTimestamp = true;
                options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
            });
        }

        builder.Services.AddServiceDiscovery();
        builder.Services.AddSingleton(new Branding(builder.Configuration[$"{Branding.Section}:AppName"]));
        // A service that can reach Identity.API follows the name an admin sets in Settings (BrandingRefresher), unless it
        // never says the name (Branding:Refresh false).
        if (builder.Configuration.GetSection("services:identity-api").Exists() && builder.Configuration.GetValue($"{Branding.Section}:Refresh", true))
        {
            builder.Services.AddHttpClient(BrandingRefresher.ClientName, client => client.BaseAddress = new Uri("https+http://identity-api/"));
            builder.Services.AddHostedService<BrandingRefresher>();
        }

        builder.Services.ConfigureHttpClientDefaults(http =>
        {
            // First, so it is outside the resilience handler.
            http.AddHttpMessageHandler(() => new RefusedCallHandler());
            http.AddStandardResilienceHandler(PostOnce.Configure);
            http.AddServiceDiscovery();
        });

        return builder;
    }

    /// <summary>
    /// One try per request for this client: takes off the retries, circuit breaker and timeouts every client gets by
    /// default (<see cref="AddServiceDefaults"/>). For a call whose caller would sooner hear at once that it failed,
    /// or that waits out the other side's limits itself. The client's own <c>Timeout</c> still applies.
    /// </summary>
    public static IHttpClientBuilder WithoutResilience(this IHttpClientBuilder http)
    {
#pragma warning disable EXTEXP0001 // RemoveAllResilienceHandlers is experimental. Catalog.Embeddings, which can't reference this project, calls it too.
        return http.RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
    }

    /// <summary>
    /// For a client whose every POST may be carried out twice with nothing to show for it (it only asks something, or
    /// fetches a token): they are retried as a GET is, which by default they aren't (<see cref="PostOnce"/>).
    /// </summary>
    public static IHttpClientBuilder WithRepeatablePosts(this IHttpClientBuilder http)
    {
        http.WithoutResilience().AddStandardResilienceHandler();
        return http;
    }

    public static TBuilder ConfigureOpenTelemetry<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.Logging.AddOpenTelemetry(logging =>
        {
            logging.IncludeFormattedMessage = true;
            logging.IncludeScopes = true;
        });

        builder.Services.AddOpenTelemetry()
            .WithMetrics(metrics =>
            {
                metrics.AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddRuntimeInstrumentation()
                    // The services' own meters (TvTracker.Catalog.TvMaze, ...).
                    .AddMeter("TvTracker.*");
            })
            .WithTracing(tracing =>
            {
                tracing.AddSource(builder.Environment.ApplicationName)
                    .AddSource("TvTracker.EventBus")
                    .AddAspNetCoreInstrumentation(options =>
                        // Don't trace health check requests, or what the ops portal polls (everything under /ops)
                        options.Filter = context =>
                            !context.Request.Path.StartsWithSegments(HealthEndpointPath)
                            && !context.Request.Path.StartsWithSegments(AlivenessEndpointPath)
                            && !context.Request.Path.StartsWithSegments(DevOpsPath))
                    .AddHttpClientInstrumentation();
            });

        builder.AddOpenTelemetryExporters();

        return builder;
    }

    private static TBuilder AddOpenTelemetryExporters<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        var useOtlpExporter = !string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);

        if (useOtlpExporter)
        {
            builder.Services.AddOpenTelemetry().UseOtlpExporter();
        }

        return builder;
    }

    public static TBuilder AddDefaultHealthChecks<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.Services.AddHealthChecks()
            // "live" tag: the process is up and responsive
            .AddCheck("self", () => HealthCheckResult.Healthy(), ["live"]);

        return builder;
    }

    public static WebApplication MapDefaultEndpoints(this WebApplication app)
    {
        // Mapped in every environment: a deployment's liveness and readiness probes need them as much as the local
        // orchestrator does. They answer with the overall status only ("Healthy"), never a check's detail, so being
        // reachable through the web app or the mobile gateway tells a caller nothing more than that the service is up.

        // All health checks must pass for the app to be ready to accept traffic
        app.MapHealthChecks(HealthEndpointPath);

        // Only "live" checks must pass for the app to be considered alive
        app.MapHealthChecks(AlivenessEndpointPath, new HealthCheckOptions
        {
            Predicate = r => r.Tags.Contains("live")
        });

        // For a developer's ops portal (src/Tools/TvTracker.OpsPortal): each alert this service checks and what it
        // last found ("3 events unpublished, the oldest 12 min old").
        app.MapDevOps(AlertsEndpointPath, (IServiceProvider services) =>
            (services.GetService<AlertMonitor>()?.States ?? [])
                .Select(s => new { Name = s.Key, Checked = s.Value is not null, Firing = s.Value?.Firing ?? false, s.Value?.Detail }));

        // And why /health says what it says: each check by name, with what it found. /health itself stays one word, which
        // is all an orchestrator reads.
        app.MapDevOps(HealthChecksEndpointPath, async (HealthCheckService health, CancellationToken ct) =>
            (await health.CheckHealthAsync(ct)).Entries.Select(e => new
            {
                Name = e.Key,
                Status = e.Value.Status.ToString(),
                Detail = e.Value.Description ?? e.Value.Exception?.Message
            }));

        return app;
    }

    /// <summary>
    /// Maps a GET that a developer's ops portal reads with no sign-in, in Development only: anywhere else this maps
    /// nothing, wherever it is called from, so such an endpoint can't reach a deployment by a moved line.
    /// </summary>
    public static void MapDevOps(this WebApplication app, string pattern, Delegate handler)
    {
        if (app.Environment.IsDevelopment())
        {
            app.MapGet(pattern, handler);
        }
    }
}
