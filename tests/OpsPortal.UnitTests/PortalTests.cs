using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.OpsPortal;

namespace OpsPortal.UnitTests;

/// <summary>
/// The portal's own answers, with the services it asks stood in for: what a service's health and alerts come back as,
/// what a service that doesn't answer looks like, and what is passed on to Catalog.API.
/// </summary>
public sealed class PortalTests : IAsyncLifetime
{
    private readonly Services outside = new();
    private WebApplication app = null!;
    private HttpClient portal = null!;

    public async ValueTask InitializeAsync()
    {
        app = await StartedAsync();
        portal = app.GetTestClient();
    }

    public async ValueTask DisposeAsync()
    {
        portal.Dispose();
        await app.DisposeAsync();
        outside.Dispose();
    }

    private async Task<JsonElement> GetAsync(string path, HttpClient? from = null)
    {
        using var response = await (from ?? portal).GetAsync(path, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<Dictionary<string, JsonElement>> ServicesAsync(HttpClient? from = null) =>
        (await GetAsync("/api/services", from)).EnumerateArray().ToDictionary(s => s.GetProperty("name").GetString()!);

    [Fact]
    public async Task Every_service_is_asked_at_its_launch_profiles_port_and_one_that_doesnt_answer_is_down()
    {
        outside.Answers["http://localhost:5102/health"] = Services.Text("Healthy");

        var services = await ServicesAsync();

        Assert.Equal(
            ["identity-api", "catalog-api", "catalog-sync", "analytics-api", "analytics-worker", "social-api", "notifications-api",
                "financials-api", "mobile-bff", "webapp"],
            services.Keys);
        Assert.Equal("Healthy", services["catalog-api"].GetProperty("status").GetString());
        Assert.Equal("http://localhost:5102/", services["catalog-api"].GetProperty("url").GetString());
        Assert.Equal("Down", services["social-api"].GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, services["social-api"].GetProperty("alerts").ValueKind);
    }

    [Fact]
    public async Task A_service_that_isnt_ready_says_so_in_its_503_and_anything_else_is_shown_by_its_status()
    {
        outside.Answers["http://localhost:5111/health"] = Services.Text("Unhealthy", HttpStatusCode.ServiceUnavailable);
        outside.Answers["http://localhost:5106/health"] = Services.Text("Degraded");
        outside.Answers["http://localhost:5120/health"] = Services.Text("<html>not found</html>", HttpStatusCode.NotFound);

        var services = await ServicesAsync();

        Assert.Equal("Unhealthy", services["social-api"].GetProperty("status").GetString());
        Assert.Equal("Degraded", services["notifications-api"].GetProperty("status").GetString());
        Assert.Equal("HTTP 404", services["webapp"].GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_service_that_isnt_healthy_is_asked_which_checks_failed_and_a_healthy_one_isnt()
    {
        outside.Answers["http://localhost:5111/health"] = Services.Text("Unhealthy", HttpStatusCode.ServiceUnavailable);
        outside.Answers["http://localhost:5111/ops/health"] = Services.Json(
            """[{"name":"self","status":"Healthy","detail":null},{"name":"rabbitmq","status":"Unhealthy","detail":"None of the specified endpoints were reachable"}]""");
        outside.Answers["http://localhost:5102/health"] = Services.Text("Healthy");
        outside.Answers["http://localhost:5102/ops/health"] = Services.Json("[]");
        // Not in Development: it says it is unhealthy and has no more to say.
        outside.Answers["http://localhost:5106/health"] = Services.Text("Unhealthy", HttpStatusCode.ServiceUnavailable);

        var services = await ServicesAsync();

        Assert.Equal(
            [("self", "Healthy", null), ("rabbitmq", "Unhealthy", "None of the specified endpoints were reachable")],
            DevOpsEndpointsTests.Checks(services["social-api"].GetProperty("checks")));
        Assert.Equal(JsonValueKind.Null, services["catalog-api"].GetProperty("checks").ValueKind);
        Assert.DoesNotContain((HttpMethod.Get, "http://localhost:5102/ops/health"), outside.Asked);
        Assert.Equal(JsonValueKind.Null, services["notifications-api"].GetProperty("checks").ValueKind);
    }

    [Fact]
    public async Task A_services_alerts_come_with_it_and_one_outside_Development_has_none_to_show()
    {
        outside.Answers["http://localhost:5115/health"] = Services.Text("Degraded");
        outside.Answers["http://localhost:5115/ops/alerts"] = Services.Json(
            """[{"name":"outbox-backlog","checked":true,"firing":true,"detail":"3 events unpublished, the oldest 12 min old"}]""");
        outside.Answers["http://localhost:5101/health"] = Services.Text("Healthy");
        outside.Answers["http://localhost:5101/ops/alerts"] = Services.Text("", HttpStatusCode.NotFound);

        var services = await ServicesAsync();

        var alert = Assert.Single(services["financials-api"].GetProperty("alerts").EnumerateArray());
        Assert.Equal(("outbox-backlog", true, "3 events unpublished, the oldest 12 min old"),
            (alert.GetProperty("name").GetString(), alert.GetProperty("firing").GetBoolean(), alert.GetProperty("detail").GetString()));
        Assert.Equal(JsonValueKind.Null, services["identity-api"].GetProperty("alerts").ValueKind);
    }

    [Fact]
    public async Task A_service_at_another_address_is_asked_there()
    {
        outside.Answers["http://elsewhere:6002/health"] = Services.Text("Healthy");
        await using var moved = await StartedAsync("--Services:catalog-api=http://elsewhere:6002");

        var catalog = (await ServicesAsync(moved.GetTestClient()))["catalog-api"];

        Assert.Equal(("http://elsewhere:6002/", "Healthy"), (catalog.GetProperty("url").GetString(), catalog.GetProperty("status").GetString()));
    }

    [Fact]
    public async Task The_accounts_and_the_money_are_each_services_own_and_missing_when_it_doesnt_answer()
    {
        outside.Answers["http://localhost:5101/ops/stats"] = Services.Json("""{"accounts":12,"onPaidPlan":3,"newAccounts":[]}""");

        var business = await GetAsync("/api/business");

        Assert.Equal(12, business.GetProperty("accounts").GetProperty("accounts").GetInt32());
        Assert.Equal(JsonValueKind.Null, business.GetProperty("money").ValueKind);
    }

    [Fact]
    public async Task The_catalogs_dashboard_and_figures_are_passed_on_as_they_came_and_never_kept()
    {
        outside.Answers["http://localhost:5102/ops/stats"] = Services.Json("""{"catalog":{"shows":40}}""");

        using var stats = await portal.GetAsync("/ops/stats", Ct);

        Assert.Equal("""{"catalog":{"shows":40}}""", await stats.Content.ReadAsStringAsync(Ct));
        Assert.Equal("application/json", stats.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-store", stats.Headers.CacheControl?.ToString());
        // With the catalog not there, the page is told so rather than left waiting.
        using var page = await portal.GetAsync("/ops", Ct);
        Assert.Equal(HttpStatusCode.BadGateway, page.StatusCode);
    }

    [Fact]
    public async Task Dead_letters_are_replayed_only_for_the_pages_own_button()
    {
        outside.Answers["http://localhost:5102/ops/dead-letters/replay"] = Services.Json("""{"social":2}""");

        using var another = await portal.PostAsync("/ops/dead-letters/replay", null, Ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/ops/dead-letters/replay") { Headers = { { "X-Ops-Action", "replay" } } };
        using var pressed = await portal.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, another.StatusCode);
        Assert.Equal("""{"social":2}""", await pressed.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpMethod.Post, Assert.Single(outside.Asked, r => r.Url.EndsWith("/replay", StringComparison.Ordinal)).Method);
        // Catalog.API refuses a replay without the header, so the portal has to pass it on.
        Assert.Equal(["replay"], outside.OpsActions);
    }

    private async Task<WebApplication> StartedAsync(params string[] args)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Services.AddPortal();
        builder.Services.ConfigureHttpClientDefaults(client => client.ConfigurePrimaryHttpMessageHandler(() => outside));
        var other = builder.Build();
        other.MapPortal();
        await other.StartAsync(Ct);
        return other;
    }

    /// <summary>
    /// The services the portal asks: what is set in <see cref="Answers"/> by address; nothing else is listening.
    /// </summary>
    private sealed class Services : HttpMessageHandler
    {
        public Dictionary<string, Func<HttpResponseMessage>> Answers { get; } = [];

        public List<(HttpMethod Method, string Url)> Asked { get; } = [];

        /// <summary>What each request that carried the replay header said in it.</summary>
        public List<string> OpsActions { get; } = [];

        public static Func<HttpResponseMessage> Text(string body, HttpStatusCode status = HttpStatusCode.OK) =>
            () => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "text/plain") };

        public static Func<HttpResponseMessage> Json(string body) =>
            () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            lock (Asked)
            {
                Asked.Add((request.Method, url));
                if (request.Headers.TryGetValues("X-Ops-Action", out var actions))
                {
                    OpsActions.AddRange(actions);
                }
            }
            return Answers.TryGetValue(url, out var answer)
                ? Task.FromResult(answer())
                : Task.FromException<HttpResponseMessage>(new HttpRequestException("Connection refused"));
        }
    }
}
