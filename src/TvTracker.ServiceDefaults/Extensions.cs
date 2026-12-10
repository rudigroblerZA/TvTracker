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
            http.AddStandardResilienceHandler();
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
                        // Don't trace health check requests
                        options.Filter = context =>
                            !context.Request.Path.StartsWithSegments(HealthEndpointPath)
                            && !context.Request.Path.StartsWithSegments(AlivenessEndpointPath))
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

        return app;
    }
}
