using System.Net;
using System.Net.Http.Json;
using Financials.API.Apis;
using Financials.API.Services;
using Microsoft.EntityFrameworkCore;
using TvTracker.IntegrationEvents;

namespace Financials.IntegrationTests;

/// <summary>
/// The clicks Catalog.API reports and the admins' affiliate report made of them, asked over HTTP
/// (<see cref="FinancialsApp"/>): what a click is kept as, and what the report counts in its window. The report is of
/// every click there is, so each test starts from none.
/// </summary>
public sealed class AffiliateReportApiTests : IClassFixture<FinancialsApp>, IAsyncLifetime
{
    private const string Report = "/api/v1/affiliates/report";
    private const string Key = "a-key-the-network-sends";
    private const string Program = "netflix-us";

    private readonly FinancialsApp app;
    private readonly HttpClient admin;

    public AffiliateReportApiTests(FinancialsApp app)
    {
        this.app = app;
        admin = app.Admin();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await using (var db = app.Context())
        {
            await db.AffiliateConversions.ExecuteDeleteAsync(Ct);
            await db.OutboundClicks.ExecuteDeleteAsync(Ct);
        }
        using var saved = await admin.PutAsJsonAsync($"/api/v1/affiliates/programs/{Program}",
            new SaveAffiliateProgramRequest(["Netflix"], [], "https://net.example/c?u={url}&sub={click}", Key, "USD", Test: false), Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
    }

    public ValueTask DisposeAsync()
    {
        admin.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task SaleAsync(Guid click, string transaction, string amount)
    {
        using var answer = await app.Visitor.GetAsync($"/api/v1/affiliates/postback/{Program}?click={click}&transaction={transaction}&amount={amount}&key={Key}", Ct);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
    }

    // --- Clicks -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_click_is_kept_as_reported_with_nothing_about_who_clicked()
    {
        var (click, show, at) = (Guid.CreateVersion7(), Guid.NewGuid(), app.Time.GetUtcNow().AddMinutes(-3));

        await app.DeliverAsync(new OutboundClickedIntegrationEvent(click, show, "Harbour Lights", "Netflix", "stream", "show", "GB", OutboundSurfaces.WhereToWatch,
            "plus", Program, at));

        await using var db = app.Context();
        var kept = await db.OutboundClicks.AsNoTracking().SingleAsync(c => c.Id == click, Ct);
        Assert.Equal((show, "Harbour Lights", "Netflix", "stream", "show", "GB", OutboundSurfaces.WhereToWatch, "plus", Program, at.UtcDateTime),
            (kept.ShowId, kept.ShowTitle, kept.Service, kept.Type, kept.Link, kept.Region, kept.Surface, kept.Plan, kept.Program, kept.ClickedAtUtc));
    }

    [Fact]
    public async Task A_click_delivered_twice_or_sent_again_as_a_new_event_is_kept_once()
    {
        var click = new OutboundClickedIntegrationEvent(Guid.CreateVersion7(), Guid.NewGuid(), "Harbour Lights", "Netflix", "stream", "show", "US",
            OutboundSurfaces.WatchNow, "free", null, app.Time.GetUtcNow());

        await app.DeliverAsync(click);
        await app.DeliverAsync(click);
        await app.DeliverAsync(click with { Id = Guid.NewGuid(), ShowTitle = "Harbour Lights (renamed)" });

        await using var db = app.Context();
        var kept = await db.OutboundClicks.AsNoTracking().SingleAsync(c => c.Id == click.ClickId, Ct);
        Assert.Equal(("Harbour Lights", null), (kept.ShowTitle, kept.Program));
    }

    [Fact]
    public async Task A_title_longer_than_the_column_is_cut_to_fit()
    {
        var click = new OutboundClickedIntegrationEvent(Guid.CreateVersion7(), Guid.NewGuid(), new string('t', 300), "Netflix", "stream", "show", "US",
            OutboundSurfaces.WatchNow, "free", null, app.Time.GetUtcNow());

        await app.DeliverAsync(click);

        await using var db = app.Context();
        Assert.Equal(new string('t', 256), (await db.OutboundClicks.AsNoTracking().SingleAsync(c => c.Id == click.ClickId, Ct)).ShowTitle);
    }

    // --- The report ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_report_counts_the_windows_clicks_and_the_sales_reported_in_it()
    {
        var today = DateOnly.FromDateTime(app.Time.GetUtcNow().UtcDateTime);
        var (lights, tides) = (Guid.NewGuid(), Guid.NewGuid());
        var sold = await app.ClickAsync(Program, showId: lights, plan: "plus");
        await app.ClickAsync(Program, ago: TimeSpan.FromDays(3), showId: lights, surface: OutboundSurfaces.WhereToWatch);
        await app.ClickAsync(null, service: "Hulu", showId: tides, title: "Low Tides");
        var longAgo = await app.ClickAsync(Program, ago: TimeSpan.FromDays(40), showId: tides, title: "Low Tides");
        await SaleAsync(sold, "tx-1", "4.50");
        // Reported now for a click from before the window: the money was earned now.
        await SaleAsync(longAgo, "tx-2", "1.25");

        var report = await FinancialsApp.GetAsync<AffiliateReportDto>(admin, Report);

        Assert.Equal((today.AddDays(-29), today), (report.From, report.To));
        Assert.Equal((3, 2, 2), (report.Clicks, report.AffiliatedClicks, report.Conversions));
        Assert.Equal([new Money("USD", 5.75m)], report.Revenue);
        Assert.Equal(
        [
            new AffiliateServiceRowDto("Netflix", Program, 2, 2, 5.75m, "USD", 2.875m, 1),
            new AffiliateServiceRowDto("Hulu", null, 1, 0, 0, null, null, null)
        ], report.Services);
        Assert.Equal([new AffiliateBreakdownDto(OutboundSurfaces.WatchNow, 2, 2), new AffiliateBreakdownDto(OutboundSurfaces.WhereToWatch, 1, 0)], report.Surfaces);
        Assert.Equal([new AffiliateBreakdownDto("free", 2, 1), new AffiliateBreakdownDto("plus", 1, 1)], report.Plans);
        Assert.Equal(30, report.Days.Count);
        Assert.Equal(new AffiliateDayDto(today, 2, 2), report.Days[^1]);
        Assert.Equal(new AffiliateDayDto(today.AddDays(-3), 1, 0), report.Days[^4]);
        Assert.Equal([new AffiliateShowRowDto(lights, "Harbour Lights", 2, 1), new AffiliateShowRowDto(tides, "Low Tides", 1, 1)], report.Shows);
    }

    [Fact]
    public async Task The_window_is_as_many_days_as_asked_for_from_one_to_a_year()
    {
        var today = DateOnly.FromDateTime(app.Time.GetUtcNow().UtcDateTime);
        await app.ClickAsync(Program);
        await app.ClickAsync(Program, ago: TimeSpan.FromDays(3));
        await app.ClickAsync(Program, ago: TimeSpan.FromDays(40));
        await app.ClickAsync(Program, ago: TimeSpan.FromDays(400));

        var day = await FinancialsApp.GetAsync<AffiliateReportDto>(admin, $"{Report}?days=1");
        var none = await FinancialsApp.GetAsync<AffiliateReportDto>(admin, $"{Report}?days=0");
        var week = await FinancialsApp.GetAsync<AffiliateReportDto>(admin, $"{Report}?days=7");
        var most = await FinancialsApp.GetAsync<AffiliateReportDto>(admin, $"{Report}?days=5000");

        Assert.Equal((today, 1, 1), (day.From, day.Clicks, day.Days.Count));
        Assert.Equal((today, 1), (none.From, none.Clicks));
        Assert.Equal((today.AddDays(-6), 2, 7), (week.From, week.Clicks, week.Days.Count));
        Assert.Equal((today.AddDays(-364), 3, 365), (most.From, most.Clicks, most.Days.Count));
    }

    [Fact]
    public async Task A_number_of_days_that_isnt_one_is_a_bad_request()
    {
        using var answer = await admin.GetAsync($"{Report}?days=lots", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
    }

    [Fact]
    public async Task The_report_lists_the_programs_in_use_and_never_a_link_or_a_key()
    {
        using var off = await admin.PutAsJsonAsync("/api/v1/affiliates/programs/switched-off",
            new SaveAffiliateProgramRequest(["Mubi"], [], "https://mubi.example/?u={url}&c={click}", Key, "USD", Test: false, Enabled: false), Ct);

        using var answer = await admin.GetAsync(Report, Ct);
        var body = await answer.Content.ReadAsStringAsync(Ct);
        var report = (await answer.Content.ReadFromJsonAsync<AffiliateReportDto>(Ct))!;

        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        Assert.Equal([Program, "configured-prime"], report.Programs.Select(p => p.Name));
        Assert.Equal([AffiliateSources.Settings, AffiliateSources.Configuration], report.Programs.Select(p => p.Source));
        Assert.DoesNotContain(Key, body, StringComparison.Ordinal);
        Assert.DoesNotContain("the-configured-programs-key", body, StringComparison.Ordinal);
        Assert.DoesNotContain("net.example", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_no_clicks_the_report_is_a_row_for_each_day_and_nothing_else()
    {
        var report = await FinancialsApp.GetAsync<AffiliateReportDto>(admin, $"{Report}?days=3");

        Assert.Equal((0, 0, 0), (report.Clicks, report.AffiliatedClicks, report.Conversions));
        Assert.Empty(report.Revenue);
        Assert.Empty(report.Services);
        Assert.Empty(report.Shows);
        Assert.All(report.Days, d => Assert.Equal((0, 0), (d.Clicks, d.Conversions)));
    }
}
