using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Analytics.API.Apis;
using Microsoft.EntityFrameworkCore;
using TvTracker;
using TvTracker.IntegrationEvents;

namespace Analytics.IntegrationTests;

/// <summary>
/// Your Services over HTTP: the directory with its prices and logos, the services a member keeps, and the report made
/// of their own month of watching (<see cref="AnalyticsWorld"/>'s Ana pays for Netflix and watched Harbour there).
/// </summary>
public sealed class ServicesApiTests(AnalyticsWorld world) : IClassFixture<AnalyticsWorld>
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47];

    private readonly AnalyticsApp app = world.App;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<HttpClient> PlusMemberAsync(string userId)
    {
        await app.PutOnPlusAsync(userId);
        return app.ClientFor(userId);
    }

    [Fact]
    public async Task The_directory_lists_every_service_with_its_price_networks_and_the_logos_that_came()
    {
        // The logo host has Netflix's and nobody else's.
        app.Outside = request => request.RequestUri!.Query.Contains("domain=netflix.com", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Png) { Headers = { ContentType = new MediaTypeHeaderValue("image/png") } } }
            : new HttpResponseMessage(HttpStatusCode.NotFound);

        var directory = await AnalyticsApp.GetAsync<ServiceDirectoryDto>(app.ClientFor(AnalyticsWorld.Ana), "/api/v1/networks/services");

        Assert.Equal((NetworkServices.PricesAsOf, NetworkServices.All.Count), (directory.PricesAsOf, directory.Services.Count));
        var netflix = directory.Services.Single(s => s.Key == "netflix");
        Assert.Equal(("Netflix", 8.99m, $"data:image/png;base64,{Convert.ToBase64String(Png)}"), (netflix.Name, netflix.MonthlyUsd, netflix.Logo));
        Assert.Contains("Netflix", netflix.Networks);
        Assert.Null(directory.Services.Single(s => s.Key == "hulu").Logo);
    }

    [Fact]
    public async Task A_member_on_plus_keeps_their_services_and_setting_them_again_replaces_the_list()
    {
        var userId = AnalyticsWorld.NewMember();
        var member = await PlusMemberAsync(userId);

        using var set = await member.PutAsJsonAsync("/api/v1/me/services", new SetMyServicesRequest(["netflix", "hulu", "netflix"]), Ct);
        var first = await AnalyticsApp.GetAsync<MyServicesDto>(member, "/api/v1/me/services");
        using var replaced = await member.PutAsJsonAsync("/api/v1/me/services", new SetMyServicesRequest(["hulu", "pbs"]), Ct);
        var second = await AnalyticsApp.GetAsync<MyServicesDto>(member, "/api/v1/me/services");

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (set.StatusCode, replaced.StatusCode));
        Assert.Equal((Plans.Plus, true), (first.Plan, first.Allowed));
        Assert.Equal(["hulu", "netflix"], first.Services.Order());
        Assert.Equal(["hulu", "pbs"], second.Services.Order());
        await using var db = app.Context();
        var stored = await db.UserServices.AsNoTracking().Where(s => s.UserId == userId).OrderBy(s => s.ServiceKey).ToListAsync(Ct);
        Assert.Equal([("hulu", app.Time.GetUtcNow().UtcDateTime), ("pbs", app.Time.GetUtcNow().UtcDateTime)], stored.Select(s => (s.ServiceKey, s.AddedAtUtc)));
        // Ana's own list is as it was.
        Assert.Equal(["netflix"], await db.UserServices.AsNoTracking().Where(s => s.UserId == AnalyticsWorld.Ana).Select(s => s.ServiceKey).ToListAsync(Ct));
    }

    [Fact]
    public async Task A_list_with_an_unknown_service_or_no_list_at_all_is_refused_and_nothing_is_stored()
    {
        var userId = AnalyticsWorld.NewMember();
        var member = await PlusMemberAsync(userId);

        using var unknown = await member.PutAsJsonAsync("/api/v1/me/services", new SetMyServicesRequest(["netflix", "quibi"]), Ct);
        using var missing = await member.PutAsJsonAsync("/api/v1/me/services", new SetMyServicesRequest(null), Ct);

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (unknown.StatusCode, missing.StatusCode));
        using var problem = JsonDocument.Parse(await unknown.Content.ReadAsStringAsync(Ct));
        Assert.Equal("Unknown service: quibi.", problem.RootElement.GetProperty("errors").GetProperty("services")[0].GetString());
        await using var db = app.Context();
        Assert.False(await db.UserServices.AnyAsync(s => s.UserId == userId, Ct));
    }

    [Fact]
    public async Task The_report_prices_the_members_own_month_of_watching_and_names_a_service_they_lack_for_what_is_coming()
    {
        var report = await AnalyticsApp.GetAsync<ServicesReportDto>(app.ClientFor(AnalyticsWorld.Ana), "/api/v1/me/services/report");

        Assert.Equal((30, 8.99m, 0, 200), (report.WindowDays, report.MonthlyUsd, report.UnknownPrices, report.Minutes));
        // Four episodes of 50 minutes on $8.99 a month: $2.70 an hour.
        var netflix = Assert.Single(report.Services);
        Assert.Equal(("netflix", 200, 2.7m, "pricey"), (netflix.Key, netflix.Minutes, netflix.CostPerHour, netflix.Verdict));
        Assert.Equal([new ServiceShowDto(AnalyticsWorld.Harbour, "Harbour", 200, 4, null)], netflix.Watched);
        Assert.Equal([new ServiceShowDto(AnalyticsWorld.Harbour, "Harbour", 0, 1, AnalyticsWorld.HarbourNext)], netflix.Coming);
        // Orchard, which she follows, is back within the month on a service she doesn't have.
        var apple = Assert.Single(report.Missing);
        Assert.Equal("apple-tv", apple.Key);
        Assert.Equal([new ServiceShowDto(AnalyticsWorld.Orchard, "Orchard", 0, 1, AnalyticsWorld.OrchardSeasonTwo)], apple.Coming);
    }

    [Fact]
    public async Task A_member_with_no_services_has_an_empty_report_whatever_others_watched()
    {
        var member = await PlusMemberAsync(AnalyticsWorld.NewMember());

        var report = await AnalyticsApp.GetAsync<ServicesReportDto>(member, "/api/v1/me/services/report");

        Assert.Equal((0m, 0, 0, 0), (report.MonthlyUsd, report.Minutes, report.Services.Count, report.Missing.Count));
    }
}

/// <summary>
/// Your Services with its flag's plan rule taken off (the flags page can): the endpoints are there for everyone, and
/// keeping services is still part of the paid plans, which the endpoints themselves see to.
/// </summary>
public sealed class ServicesOnEveryPlanTests : IClassFixture<AnalyticsApp>
{
    private readonly AnalyticsApp app;

    public ServicesOnEveryPlanTests(AnalyticsApp app)
    {
        this.app = app;
        app.OpenToEveryPlan.Add(FeatureFlags.YourServices);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_member_on_free_is_told_keeping_services_isnt_on_their_plan()
    {
        var userId = AnalyticsWorld.NewMember();
        var member = app.ClientFor(userId);

        var mine = await AnalyticsApp.GetAsync<MyServicesDto>(member, "/api/v1/me/services");
        using var set = await member.PutAsJsonAsync("/api/v1/me/services", new SetMyServicesRequest(["netflix"]), Ct);
        using var report = await member.GetAsync("/api/v1/me/services/report", Ct);

        Assert.Equal((Plans.Free, false, 0), (mine.Plan, mine.Allowed, mine.Services.Count));
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (set.StatusCode, report.StatusCode));
        using var problem = JsonDocument.Parse(await set.Content.ReadAsStringAsync(Ct));
        Assert.Equal((PlanRefusal.ProblemType, "Not on your plan"),
            (problem.RootElement.GetProperty("type").GetString(), problem.RootElement.GetProperty("title").GetString()));
        await using var db = app.Context();
        Assert.False(await db.UserServices.AnyAsync(s => s.UserId == userId, Ct));
    }

    [Fact]
    public async Task A_member_on_plus_keeps_services_as_before()
    {
        var userId = AnalyticsWorld.NewMember();
        await app.PutOnPlusAsync(userId);

        using var set = await app.ClientFor(userId).PutAsJsonAsync("/api/v1/me/services", new SetMyServicesRequest(["netflix"]), Ct);

        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        var kept = (await set.Content.ReadFromJsonAsync<MyServicesDto>(Ct))!;
        Assert.Equal((Plans.Plus, true), (kept.Plan, kept.Allowed));
        Assert.Equal(["netflix"], kept.Services);
        await using var db = app.Context();
        Assert.Equal(["netflix"], await db.UserServices.AsNoTracking().Where(s => s.UserId == userId).Select(s => s.ServiceKey).ToListAsync(Ct));
    }
}

/// <summary>
/// A flag that is off closes its endpoints to everyone, whatever their plan, and leaves the others open.
/// </summary>
public sealed class InsightFlagsOffTests : IClassFixture<AnalyticsApp>
{
    private readonly AnalyticsApp app;

    public InsightFlagsOffTests(AnalyticsApp app)
    {
        this.app = app;
        app.Off.UnionWith([FeatureFlags.Streaks, FeatureFlags.CallIt, FeatureFlags.TvClock, FeatureFlags.ItsComplicated]);
    }

    [Fact]
    public async Task An_insight_whose_flag_is_off_isnt_there_for_anyone()
    {
        var onPlus = AnalyticsWorld.NewMember();
        await app.PutOnPlusAsync(onPlus);
        var plus = app.ClientFor(onPlus);
        var free = app.ClientFor(AnalyticsWorld.NewMember());

        foreach (var url in new[] { "/api/v1/me/streaks", "/api/v1/me/calls", $"/api/v1/shows/{Guid.NewGuid()}/call", "/api/v1/me/tv-clock", "/api/v1/me/relationships" })
        {
            Assert.Equal((url, HttpStatusCode.NotFound), (url, await AnalyticsApp.StatusAsync(plus, url)));
            Assert.Equal((url, HttpStatusCode.NotFound), (url, await AnalyticsApp.StatusAsync(free, url)));
        }
        Assert.Equal(HttpStatusCode.OK, await AnalyticsApp.StatusAsync(free, "/api/v1/me/waiting"));
        Assert.Equal(HttpStatusCode.OK, await AnalyticsApp.StatusAsync(plus, "/api/v1/me/loved"));
    }

    [Fact]
    public async Task A_visitor_is_asked_to_sign_in_before_any_flag_is_looked_at()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, await AnalyticsApp.StatusAsync(app.Visitor, "/api/v1/me/streaks"));
    }
}
