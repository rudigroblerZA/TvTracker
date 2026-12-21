using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;

namespace OpsPortal.UnitTests;

/// <summary>
/// What every service gives the portal with no sign-in (ServiceDefaults' <c>MapDefaultEndpoints</c>): there in
/// Development, and not mapped at all anywhere else.
/// </summary>
public class DevOpsEndpointsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// A list of health checks as /ops/health gives it, and as the portal passes it on.
    /// </summary>
    internal static IEnumerable<(string? Name, string? Status, string? Detail)> Checks(JsonElement checks) =>
        checks.EnumerateArray().Select(c => (c.GetProperty("name").GetString(), c.GetProperty("status").GetString(), c.GetProperty("detail").GetString()));

    private static async Task<WebApplication> ServiceAsync(string environment)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseTestServer();
        builder.Services.AddHealthChecks()
            .AddCheck("self", () => HealthCheckResult.Healthy())
            .AddCheck("broker", () => HealthCheckResult.Unhealthy("Nothing is listening at the broker's address"));
        var app = builder.Build();
        app.MapDefaultEndpoints();
        await app.StartAsync(Ct);
        return app;
    }

    [Fact]
    public async Task In_Development_a_service_names_each_health_check_and_what_it_found()
    {
        await using var service = await ServiceAsync("Development");
        using var client = service.GetTestClient();

        var checks = await client.GetFromJsonAsync<JsonElement>("/ops/health", Ct);

        Assert.Equal(
            [("self", "Healthy", null), ("broker", "Unhealthy", "Nothing is listening at the broker's address")],
            Checks(checks));
        // What an orchestrator reads is unchanged: one word, and 503 when a check fails.
        using var health = await client.GetAsync("/health", Ct);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "Unhealthy"), (health.StatusCode, await health.Content.ReadAsStringAsync(Ct)));
    }

    [Theory]
    [InlineData("/ops/health")]
    [InlineData("/ops/alerts")]
    public async Task Outside_Development_there_is_nothing_at_the_portals_addresses(string path)
    {
        await using var service = await ServiceAsync("Production");
        using var client = service.GetTestClient();

        using var response = await client.GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
