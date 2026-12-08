using System.Net;
using System.Net.Http.Json;
using Financials.API.Apis;
using Financials.API.Payments;
using Financials.API.Services;
using Financials.Data;
using Microsoft.EntityFrameworkCore;
using TvTracker;
using TvTracker.IntegrationEvents;

namespace Financials.IntegrationTests;

/// <summary>
/// The admins' books asked over HTTP (<see cref="FinancialsApp"/>): the costs and the fee rate they enter, the
/// statement made of them with what subscriptions and affiliate links brought in, and the revenue report, whose
/// account numbers are Identity's. The figures are of everything there is, so each test starts from empty books.
/// </summary>
public sealed class FinancialsAdminApiTests : IClassFixture<FinancialsApp>, IAsyncLifetime
{
    private const string Costs = "/api/v1/financials/costs";
    private const string Fees = "/api/v1/financials/fees";

    private readonly FinancialsApp app;
    private readonly HttpClient admin;
    private readonly HttpClient member;

    public FinancialsAdminApiTests(FinancialsApp app)
    {
        this.app = app;
        admin = app.Admin();
        member = app.ClientFor($"member-{Guid.NewGuid():N}", "Ines");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DateTime Now => app.Time.GetUtcNow().UtcDateTime;

    public async ValueTask InitializeAsync()
    {
        await using var db = app.Context();
        await db.CostItems.ExecuteDeleteAsync(Ct);
        await db.FeeSettings.ExecuteDeleteAsync(Ct);
        await db.Receipts.ExecuteDeleteAsync(Ct);
        await db.Subscriptions.ExecuteDeleteAsync(Ct);
        await db.CheckoutSessions.ExecuteDeleteAsync(Ct);
        await db.AffiliateConversions.ExecuteDeleteAsync(Ct);
        await db.OutboundClicks.ExecuteDeleteAsync(Ct);
        (app.Outside.IdentityDown, app.Outside.Accounts) = (false, """{"accounts":0,"onPaidPlan":0,"newAccounts":[]}""");
    }

    public ValueTask DisposeAsync()
    {
        admin.Dispose();
        member.Dispose();
        return ValueTask.CompletedTask;
    }

    private static CostItemRequest Cost(string? name = "Server", string? category = "hosting", decimal amount = 40m, string? currency = "USD",
        string? recurrence = "monthly", string startsOn = "2026-01-01", string? endsOn = null, string? notes = null) =>
        new(name, category, amount, currency, recurrence, DateOnly.Parse(startsOn, System.Globalization.CultureInfo.InvariantCulture),
            endsOn is null ? null : DateOnly.Parse(endsOn, System.Globalization.CultureInfo.InvariantCulture), notes);

    private async Task<CostItemDto> AddedAsync(CostItemRequest cost)
    {
        using var added = await admin.PostAsJsonAsync(Costs, cost, Ct);
        return await FinancialsApp.ReadAsync<CostItemDto>(added);
    }

    /// <summary>
    /// A subscription with one payment, as the ledger leaves them; the checkout it came from when
    /// <paramref name="checkout"/> is set.
    /// </summary>
    private async Task PaidAsync(string user, decimal amount, string currency, DateTime paidAt, string interval = PlanPrices.Month, decimal refunded = 0,
        bool ended = false, bool checkout = true)
    {
        await using var db = app.Context();
        var subscription = new Subscription
        {
            Id = Guid.NewGuid(),
            UserId = user,
            Provider = "test",
            ProviderSubscriptionId = $"sub-{Guid.NewGuid():N}",
            Plan = Plans.Plus,
            Interval = interval,
            Amount = amount,
            Currency = currency,
            Status = ended ? SubscriptionStatus.Ended : SubscriptionStatus.Active,
            CurrentPeriodEndUtc = paidAt.AddMonths(1),
            CreatedAtUtc = paidAt,
            UpdatedAtUtc = paidAt,
            EndedAtUtc = ended ? Now : null
        };
        db.Subscriptions.Add(subscription);
        db.Receipts.Add(new PaymentReceipt
        {
            Id = Guid.NewGuid(),
            UserId = user,
            SubscriptionId = subscription.Id,
            Provider = "test",
            ProviderPaymentId = $"pay-{Guid.NewGuid():N}",
            Plan = Plans.Plus,
            Interval = interval,
            Amount = amount,
            Currency = currency,
            PaidAtUtc = paidAt,
            PeriodEndUtc = paidAt.AddMonths(1),
            RefundedAmount = refunded,
            RefundedAtUtc = refunded > 0 ? paidAt : null
        });
        if (checkout)
        {
            db.CheckoutSessions.Add(new CheckoutSession
            {
                Id = Guid.NewGuid(),
                UserId = user,
                Provider = "test",
                Plan = Plans.Plus,
                Interval = interval,
                Amount = amount,
                Currency = currency,
                CreatedAtUtc = paidAt,
                CompletedAtUtc = paidAt
            });
        }
        await db.SaveChangesAsync(Ct);
    }

    private async Task CommissionAsync(decimal amount, string currency = "USD")
    {
        var click = await app.ClickAsync("configured-prime", service: "Prime Video");
        await using var db = app.Context();
        db.AffiliateConversions.Add(new AffiliateConversion
        {
            Id = Guid.NewGuid(),
            ClickId = click,
            Program = "configured-prime",
            TransactionId = $"tx-{Guid.NewGuid():N}",
            Amount = amount,
            Currency = currency,
            ReceivedAtUtc = Now
        });
        await db.SaveChangesAsync(Ct);
    }

    // --- Who may ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_visitor_is_asked_to_sign_in_and_a_member_is_told_there_is_nothing_there()
    {
        var cost = await AddedAsync(Cost());
        (HttpMethod Method, string Url)[] routes =
        [
            (HttpMethod.Get, "/api/v1/financials"), (HttpMethod.Get, Costs), (HttpMethod.Post, Costs), (HttpMethod.Put, $"{Costs}/{cost.Id}"),
            (HttpMethod.Delete, $"{Costs}/{cost.Id}"), (HttpMethod.Get, Fees), (HttpMethod.Put, Fees), (HttpMethod.Delete, Fees),
            (HttpMethod.Get, "/api/v1/admin/revenue")
        ];

        foreach (var (method, url) in routes)
        {
            using var asVisitor = await app.Visitor.SendAsync(Request(method, url), Ct);
            using var asMember = await member.SendAsync(Request(method, url), Ct);

            Assert.Equal((method, url, HttpStatusCode.Unauthorized), (method, url, asVisitor.StatusCode));
            Assert.Equal((method, url, HttpStatusCode.NotFound), (method, url, asMember.StatusCode));
        }
        var kept = Assert.Single(await FinancialsApp.GetAsync<List<CostItemDto>>(admin, Costs));
        Assert.Equal((cost.Id, "Server"), (kept.Id, kept.Name));
        Assert.False((await FinancialsApp.GetAsync<FeeSettingsDto>(admin, Fees)).Set);

        static HttpRequestMessage Request(HttpMethod method, string url) => new(method, url)
        {
            Content = method == HttpMethod.Get || method == HttpMethod.Delete ? null
                : url == Fees ? JsonContent.Create(new FeeSettingsRequest(1, 1))
                : JsonContent.Create(Cost(name: "Mine now"))
        };
    }

    // --- Costs --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_cost_is_stored_tidied_and_the_costs_are_listed_by_category_then_name()
    {
        var now = Now;

        var added = await AddedAsync(Cost(name: "  Server ", category: " Hosting ", amount: 39.5m, currency: " eur ", recurrence: " Monthly ", endsOn: "2026-12-31", notes: "  two machines "));
        await AddedAsync(Cost(name: "Catalogue licence", category: "data"));
        await AddedAsync(Cost(name: "Backups", category: "hosting"));

        Assert.Equal(new CostItemDto(added.Id, "Server", "hosting", 39.5m, "EUR", "monthly", new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), "two machines"), added);
        Assert.Equal(["Catalogue licence", "Backups", "Server"], (await FinancialsApp.GetAsync<List<CostItemDto>>(admin, Costs)).Select(c => c.Name));
        await using var db = app.Context();
        var row = await db.CostItems.AsNoTracking().SingleAsync(c => c.Id == added.Id, Ct);
        Assert.Equal(("Server", "hosting", 39.5m, "EUR", CostRecurrence.Monthly, now), (row.Name, row.Category, row.Amount, row.Currency, row.Recurrence, row.UpdatedAtUtc));
    }

    [Fact]
    public async Task A_one_off_cost_keeps_no_end_date()
    {
        var added = await AddedAsync(Cost(name: "Logo", category: "marketing", recurrence: "once", startsOn: "2026-03-10", endsOn: "2026-09-01"));

        Assert.Equal(("once", null), (added.Recurrence, added.EndsOn));
    }

    [Theory]
    [InlineData("", "hosting", 40, "USD", "monthly", "A cost needs a name of at most 120 characters.")]
    [InlineData("Server", "snacks", 40, "USD", "monthly", "Choose a category: hosting, data, services, payments, marketing, legal, people, other.")]
    [InlineData("Server", "hosting", 0, "USD", "monthly", "The amount is more than zero.")]
    [InlineData("Server", "hosting", -5, "USD", "monthly", "The amount is more than zero.")]
    [InlineData("Server", "hosting", 1.999, "USD", "monthly", "The amount has at most two decimals.")]
    [InlineData("Server", "hosting", 40, "dollars", "monthly", "The currency is three letters, like USD.")]
    [InlineData("Server", "hosting", 40, "USD", "weekly", "It recurs monthly, yearly or once.")]
    public async Task A_cost_that_makes_no_sense_is_refused_and_not_stored(string name, string category, double amount, string currency, string recurrence,
        string expected)
    {
        using var refused = await admin.PostAsJsonAsync(Costs, Cost(name, category, (decimal)amount, currency, recurrence), Ct);

        Assert.Equal(expected, await FinancialsApp.ProblemAsync(refused, "cost"));
        Assert.Empty(await FinancialsApp.GetAsync<List<CostItemDto>>(admin, Costs));
    }

    [Fact]
    public async Task A_cost_that_ends_before_it_starts_is_refused()
    {
        using var refused = await admin.PostAsJsonAsync(Costs, Cost(startsOn: "2026-05-01", endsOn: "2026-04-30"), Ct);

        Assert.Equal("It can't end before it starts.", await FinancialsApp.ProblemAsync(refused, "cost"));
    }

    [Fact]
    public async Task Editing_a_cost_replaces_it_and_a_refused_edit_leaves_it_as_it_was()
    {
        var added = await AddedAsync(Cost());

        using var edited = await admin.PutAsJsonAsync($"{Costs}/{added.Id}", Cost(name: "Bigger server", amount: 80, recurrence: "yearly"), Ct);
        using var refused = await admin.PutAsJsonAsync($"{Costs}/{added.Id}", Cost(name: "Free server", amount: 0), Ct);

        Assert.Equal(new CostItemDto(added.Id, "Bigger server", "hosting", 80m, "USD", "yearly", new DateOnly(2026, 1, 1), null, null),
            await FinancialsApp.ReadAsync<CostItemDto>(edited));
        Assert.Equal("The amount is more than zero.", await FinancialsApp.ProblemAsync(refused, "cost"));
        Assert.Equal("Bigger server", Assert.Single(await FinancialsApp.GetAsync<List<CostItemDto>>(admin, Costs)).Name);
    }

    [Fact]
    public async Task Editing_a_cost_that_isnt_there_finds_nothing_and_makes_none()
    {
        using var unknown = await admin.PutAsJsonAsync($"{Costs}/{Guid.NewGuid()}", Cost(), Ct);
        using var notAnId = await admin.PutAsJsonAsync($"{Costs}/not-an-id", Cost(), Ct);

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, notAnId.StatusCode);
        Assert.Empty(await FinancialsApp.GetAsync<List<CostItemDto>>(admin, Costs));
    }

    [Fact]
    public async Task Deleting_a_cost_removes_it_and_deleting_it_again_is_as_good()
    {
        var (gone, stays) = (await AddedAsync(Cost()), await AddedAsync(Cost(name: "Domain", recurrence: "yearly")));

        using var deleted = await admin.DeleteAsync($"{Costs}/{gone.Id}", Ct);
        using var again = await admin.DeleteAsync($"{Costs}/{gone.Id}", Ct);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.Equal(stays.Id, Assert.Single(await FinancialsApp.GetAsync<List<CostItemDto>>(admin, Costs)).Id);
    }

    // --- The fee rate -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_fee_rate_is_configurations_until_an_admin_sets_one_and_again_once_it_is_cleared()
    {
        var configured = await FinancialsApp.GetAsync<FeeSettingsDto>(admin, Fees);
        using var save = await admin.PutAsJsonAsync(Fees, new FeeSettingsRequest(1.5m, 0.25m), Ct);
        using var saveAgain = await admin.PutAsJsonAsync(Fees, new FeeSettingsRequest(1.4m, 0m), Ct);
        var set = await FinancialsApp.GetAsync<FeeSettingsDto>(admin, Fees);
        await using var db = app.Context();
        var rows = await db.FeeSettings.AsNoTracking().ToListAsync(Ct);
        using var clear = await admin.DeleteAsync(Fees, Ct);

        Assert.Equal(new FeeSettingsDto(2.9m, 0.3m, false), configured);
        Assert.Equal(new FeeSettingsDto(1.5m, 0.25m, true), await FinancialsApp.ReadAsync<FeeSettingsDto>(save));
        Assert.Equal(new FeeSettingsDto(1.4m, 0m, true), await FinancialsApp.ReadAsync<FeeSettingsDto>(saveAgain));
        Assert.Equal(new FeeSettingsDto(1.4m, 0m, true), set);
        Assert.Equal((FeeSettings.OnlyId, 1.4m), Assert.Single(rows.Select(r => (r.Id, r.Percent))));
        Assert.Equal(configured, await FinancialsApp.ReadAsync<FeeSettingsDto>(clear));
        Assert.Equal(configured, await FinancialsApp.GetAsync<FeeSettingsDto>(admin, Fees));
    }

    [Fact]
    public async Task A_fee_rate_with_a_part_left_out_or_out_of_range_is_refused_and_the_rate_stays()
    {
        using var half = await admin.PutAsJsonAsync(Fees, new FeeSettingsRequest(1.5m, null), Ct);
        using var negative = await admin.PutAsJsonAsync(Fees, new FeeSettingsRequest(-1m, 0.3m), Ct);
        using var fine = await admin.PutAsJsonAsync(Fees, new FeeSettingsRequest(1.555m, 0.3m), Ct);

        Assert.Equal("Give both the percentage and the fixed part.", await FinancialsApp.ProblemAsync(half, "fees"));
        Assert.StartsWith("The percentage is between 0 and", await FinancialsApp.ProblemAsync(negative, "fees"), StringComparison.Ordinal);
        Assert.Equal("Give at most two decimals.", await FinancialsApp.ProblemAsync(fine, "fees"));
        Assert.False((await FinancialsApp.GetAsync<FeeSettingsDto>(admin, Fees)).Set);
    }

    // --- The statement ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_statement_is_each_months_income_from_both_sides_less_fees_at_the_rate_in_force_and_costs()
    {
        var today = DateOnly.FromDateTime(Now);
        var thisMonth = new DateOnly(today.Year, today.Month, 1);
        await AddedAsync(Cost(amount: 10m));
        await PaidAsync($"user-{Guid.NewGuid():N}", 100m, "USD", Now.AddHours(-2));
        // Half of this one went back: it isn't income.
        await PaidAsync($"user-{Guid.NewGuid():N}", 50m, "USD", Now.AddHours(-3), refunded: 25m);
        await CommissionAsync(5m);
        using var fees = await admin.PutAsJsonAsync(Fees, new FeeSettingsRequest(2m, 0.5m), Ct);

        var statement = await FinancialsApp.GetAsync<FinancialStatementDto>(admin, "/api/v1/financials?months=3");

        Assert.Equal(HttpStatusCode.OK, fees.StatusCode);
        Assert.Equal((thisMonth.AddMonths(-2), today, 2m, 0.5m, false), (statement.From, statement.To, statement.FeePercent, statement.FeeFixed, statement.AffiliatesOff));
        var book = Assert.Single(statement.Books);
        Assert.Equal("USD", book.Currency);
        // 125 received in two payments: 2% and 0.50 each.
        Assert.Equal(new FinancialRowDto(thisMonth, 125m, 5m, 3.5m, 10m, 116.5m), book.Months[0]);
        Assert.Equal([thisMonth, thisMonth.AddMonths(-1), thisMonth.AddMonths(-2)], book.Months.Select(m => m.Month));
        Assert.Equal((150m, 10m), (book.Recurring, book.RunningCosts));
    }

    [Fact]
    public async Task The_statement_covers_as_many_months_as_asked_for_from_one_to_three_years()
    {
        var today = DateOnly.FromDateTime(Now);
        var thisMonth = new DateOnly(today.Year, today.Month, 1);

        var one = await FinancialsApp.GetAsync<FinancialStatementDto>(admin, "/api/v1/financials?months=0");
        var year = await FinancialsApp.GetAsync<FinancialStatementDto>(admin, "/api/v1/financials");
        var most = await FinancialsApp.GetAsync<FinancialStatementDto>(admin, "/api/v1/financials?months=500");

        Assert.Equal((thisMonth, thisMonth.AddMonths(-11), thisMonth.AddMonths(-35)), (one.From, year.From, most.From));
        Assert.Empty(year.Books);
    }

    [Fact]
    public async Task With_affiliate_links_switched_off_the_statement_says_so_and_counts_no_commission()
    {
        await CommissionAsync(5m);
        app.Off.Add(FeatureFlags.Affiliates);
        try
        {
            using var fresh = app.Admin();
            var statement = await FinancialsApp.GetAsync<FinancialStatementDto>(fresh, "/api/v1/financials");

            Assert.True(statement.AffiliatesOff);
            Assert.Empty(statement.Books);
        }
        finally
        {
            app.Off.Remove(FeatureFlags.Affiliates);
        }
    }

    // --- Revenue ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_revenue_report_is_the_windows_money_beside_the_accounts_Identity_counts()
    {
        var today = DateOnly.FromDateTime(Now);
        app.Outside.Accounts = $$"""{"accounts":10,"onPaidPlan":3,"newAccounts":["{{Now.AddDays(-1):yyyy-MM-ddTHH:mm:ssZ}}"]}""";
        await PaidAsync("payer-1", 4.99m, "EUR", Now.AddHours(-2));
        await PaidAsync("payer-2", 49.99m, "USD", Now.AddDays(-2), interval: PlanPrices.Year);
        await PaidAsync("payer-3", 2.99m, "USD", Now.AddDays(-3), refunded: 2.99m, ended: true);
        await PaidAsync("payer-4", 2.99m, "USD", Now.AddDays(-45), checkout: false);
        await using (var db = app.Context())
        {
            db.CheckoutSessions.Add(new CheckoutSession { Id = Guid.NewGuid(), UserId = "browser", Provider = "test", Plan = Plans.Plus, Interval = PlanPrices.Month, Amount = 2.99m, Currency = "USD", CreatedAtUtc = Now });
            await db.SaveChangesAsync(Ct);
        }

        var report = await FinancialsApp.GetAsync<RevenueReportDto>(admin, "/api/v1/admin/revenue");

        Assert.Equal((today.AddDays(-29), today), (report.From, report.To));
        Assert.Equal((10, 1, 3, 3, 0.3), (report.Accounts, report.NewAccounts, report.PayingAccounts, report.OnPaidPlan, report.PaidShare));
        // The yearly plan counts a twelfth; the one from before the window still runs.
        Assert.Equal([new Money("EUR", 4.99m), new Money("USD", 7.16m)], report.MonthlyRecurring);
        Assert.Equal([new Money("EUR", 4.99m), new Money("USD", 49.99m)], report.Received);
        Assert.Equal((4, 3, 3, 1), (report.CheckoutsStarted, report.CheckoutsCompleted, report.NewSubscriptions, report.Ended));
        Assert.Equal([new RevenuePlanRowDto(Plans.Plus, "Pro", PlanPrices.Month, 2, 0), new RevenuePlanRowDto(Plans.Plus, "Pro", PlanPrices.Year, 1, 0)], report.Plans);
        Assert.Equal(new RevenueDayDto(today, 0, 1, 1), report.Days[^1]);
        Assert.Equal(new RevenueDayDto(today.AddDays(-1), 1, 0, 0), report.Days[^2]);
        Assert.Contains(app.Outside.Asked, r => r.Url.AbsoluteUri == OutsideWorld.Identity + "api/v1/admin/accounts?days=30");
    }

    [Fact]
    public async Task Without_Identitys_answer_the_revenue_report_shows_the_money_and_no_accounts()
    {
        app.Outside.IdentityDown = true;
        await PaidAsync("payer-1", 4.99m, "EUR", Now.AddHours(-2));

        var report = await FinancialsApp.GetAsync<RevenueReportDto>(admin, "/api/v1/admin/revenue?days=7");

        Assert.Equal((0, 0, 1, 0, 0d), (report.Accounts, report.NewAccounts, report.PayingAccounts, report.OnPaidPlan, report.PaidShare));
        Assert.Equal([new Money("EUR", 4.99m)], report.Received);
        Assert.Equal(7, report.Days.Count);
    }

    [Fact]
    public async Task The_revenue_window_is_as_many_days_as_asked_for_from_one_to_a_year()
    {
        var today = DateOnly.FromDateTime(Now);

        var day = await FinancialsApp.GetAsync<RevenueReportDto>(admin, "/api/v1/admin/revenue?days=-3");
        var most = await FinancialsApp.GetAsync<RevenueReportDto>(admin, "/api/v1/admin/revenue?days=9999");

        Assert.Equal((today, 1), (day.From, day.Days.Count));
        Assert.Equal((today.AddDays(-364), 365), (most.From, most.Days.Count));
        Assert.Contains(app.Outside.Asked, r => r.Url.Query == "?days=365");
    }
}
