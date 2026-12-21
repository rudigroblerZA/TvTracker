using System.Net;
using System.Text.Json;
using AngleSharp.Dom;
using Bunit;
using TvTracker.Tests;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;
using TvTracker.UI.Services;

namespace UI.UnitTests.Pages;

/// <summary>
/// Financials, the admins' books: what came in and went out by currency and month, the costs an admin enters, and
/// under them the payment provider and the rate it charges (<c>PaymentProviderSection</c>), each saved on its own.
/// </summary>
public class FinancialsPageTests : PageTests
{
    private const string Books = "financials/api/v1/financials", Costs = "financials/api/v1/financials/costs", Fees = "financials/api/v1/financials/fees",
        Settings = "financials/api/v1/admin/payments/settings";

    private static readonly Guid ServerId = Guid.NewGuid(), DomainId = Guid.NewGuid(), LogoId = Guid.NewGuid();

    private static readonly CostItem Server = new(ServerId, "Server", "hosting", 40, "USD", "monthly", new DateOnly(2026, 1, 1), null, "4 cores");

    private static readonly CostItem Domain = new(DomainId, "Domain", "services", 12, "USD", "yearly", new DateOnly(2025, 3, 1), new DateOnly(2027, 2, 28), null);

    private static readonly CostItem Logo = new(LogoId, "Logo", "marketing", 300, "EUR", "once", new DateOnly(2026, 5, 9), null, "");

    private static readonly FinancialRow Nothing = new(new DateOnly(2026, 12, 1), 0, 0, 0, 0, 0);

    private static FinancialRow Row(int month, decimal subscriptions, decimal affiliates, decimal fees, decimal costs) =>
        new(new DateOnly(2026, month, 1), subscriptions, affiliates, fees, costs, subscriptions + affiliates - fees - costs);

    private static FinancialBook Book(string currency, FinancialRow total, params FinancialRow[] months) => new(currency, months, total, 0, 0, 0, []);

    private static FinancialStatement Statement(params FinancialBook[] books) =>
        new(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 7), 2.9m, 0.3m, books, ["hosting", "services", "marketing", "other"], false);

    private static PaymentSettings Payments(string provider = "", string from = "configuration", string secretKey = "", string webhookSecret = "") =>
        new(provider, from, ["stripe", "polar", "test"], secretKey, webhookSecret, null, "", null, [], new Dictionary<string, string>(), true, false, null, null);

    /// <summary>
    /// The costs listed, each as its cells' texts: a cost's notes sit under its name, and its buttons side by side.
    /// </summary>
    private static List<string> CostRows(IRenderedComponent<FinancialsPage> cut) =>
        [.. cut.FindAll("section table tbody tr").Select(row => string.Join(" | ", row.QuerySelectorAll("td").Select(cell =>
            string.Join(' ', cell.ChildNodes.Select(n => n.TextContent.Trim()).Where(t => t.Length > 0)))))];

    private static IElement Button(IRenderedComponent<FinancialsPage> cut, string text) => cut.FindAll("button").Single(b => Text(b) == text);

    private static IElement CostForm(IRenderedComponent<FinancialsPage> cut) => cut.Find("form[aria-label='Add a cost'], form[aria-label='Change a cost']");

    private static IElement ProviderForm(IRenderedComponent<FinancialsPage> cut) => cut.Find("form[aria-label='Payment provider']");

    private static IElement FeesForm(IRenderedComponent<FinancialsPage> cut) => cut.Find("form[aria-label=\"The provider's fee rate\"]");

    private static T Sent<T>(string body) => JsonSerializer.Deserialize<T>(body, ApiClientBase.JsonOptions)!;

    private int Reads(string path) => Service.Calls.Count(c => c == $"GET {path}");

    /// <summary>
    /// The page as an admin finds it once the service has answered, whatever it answered.
    /// </summary>
    private IRenderedComponent<FinancialsPage> Open(FinancialStatement? statement = null, params CostItem[] costs)
    {
        SignIn();
        if (statement is not null)
        {
            Service.Get(Books, statement);
            Service.Get(Costs, costs);
        }
        var cut = Render<FinancialsPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    /// <summary>
    /// The page with the payment provider's section on it, once that is in.
    /// </summary>
    private IRenderedComponent<FinancialsPage> OpenWith(PaymentSettings? settings, FeeSettings? fees = null)
    {
        if (settings is not null)
        {
            Service.Get(Settings, settings);
        }
        if (fees is not null)
        {
            Service.Get(Fees, fees);
        }
        var cut = Open(Statement());
        cut.WaitForAssertion(() => Assert.Contains("Payment provider", Texts(cut, "h2")));
        return cut;
    }

    private static void Fill(IRenderedComponent<FinancialsPage> cut, string name, string amount, string? currency = null, string? recurrence = null, string? starts = null)
    {
        cut.Find("#cost-name").Change(name);
        cut.Find("#cost-amount").Change(amount);
        if (currency is not null)
        {
            cut.Find("#cost-currency").Change(currency);
        }
        if (recurrence is not null)
        {
            cut.Find("#cost-recurrence").Change(recurrence);
        }
        if (starts is not null)
        {
            cut.Find("#cost-starts").Change(starts);
        }
    }

    [Fact]
    public void Signed_out_it_asks_for_an_admin_to_sign_in()
    {
        var cut = Render<FinancialsPage>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in as an admin to see the financials.", cut.Markup));
        Assert.Empty(cut.FindAll("form"));
        Assert.Equal("settings", cut.Find("a").GetAttribute("href"));
    }

    [Fact]
    public void Someone_who_isnt_an_admin_is_told_so_and_gets_no_forms()
    {
        // The service answers anyone else as if there were nothing there.
        var cut = Open();

        Assert.Contains("Only admins can see the financials.", cut.Markup);
        Assert.Empty(cut.FindAll("form"));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void With_nothing_earned_or_spent_it_says_so_and_still_offers_to_add_a_cost()
    {
        var cut = Open(Statement());

        Assert.Contains("Nothing has been earned or spent yet. Add what the business pays for under Costs, below.", cut.Markup);
        Assert.Contains("January 2026 to 7 December 2026, by UTC month.", cut.Markup);
        Assert.Empty(cut.FindAll("section[aria-label^='Financials in']"));
        Assert.Empty(cut.FindAll("table"));
        Assert.Equal("Add a cost", Text(CostForm(cut).QuerySelector("h3")!));
        Assert.Equal("settings/revenue", cut.FindAll("a").Single(a => a.TextContent == "Revenue").GetAttribute("href"));
    }

    [Fact]
    public void A_book_gives_what_is_left_what_came_in_and_what_went_out_in_its_own_currency()
    {
        var total = Row(12, 1200, 34.5m, 40.25m, 480);
        var cut = Open(Statement(Book("USD", total, Row(11, 1000, 30, 35, 240), Row(12, 200, 4.5m, 5.25m, 240)) with { Recurring = 150, RunningCosts = 41, RunRate = 109 }));

        var book = cut.Find("section[aria-label='Financials in USD']");
        Assert.Equal(["+714.25 USD", "1,234.50 USD", "520.25 USD", "+109.00 USD"], book.QuerySelectorAll(".stat-value").Select(Text));
        Assert.Equal(["left in this window", "came in", "went out, fees included", "a month at today's rate: subscriptions cover the running costs"],
            book.QuerySelectorAll(".stat > .muted").Select(Text));
        Assert.Contains("Today's rate: 150.00 USD a month from running subscriptions, 41.00 USD a month in running costs.", book.TextContent);
        Assert.Equal(["Nov 2026 1,000.00 30.00 35.00 240.00 +755.00", "Dec 2026 200.00 4.50 5.25 240.00 −40.75"], book.QuerySelectorAll("tbody tr").Select(Text));
        Assert.Equal("Total 1,200.00 34.50 40.25 480.00 +714.25", Text(book.QuerySelector("tfoot tr")!));
    }

    [Fact]
    public void A_book_in_the_red_says_lost_and_that_subscriptions_dont_cover_the_running_costs()
    {
        var cut = Open(Statement(Book("ZAR", Row(12, 10, 0, 1, 12.5m)) with { RunRate = -30 }));

        var book = cut.Find("section[aria-label='Financials in ZAR']");
        Assert.Equal(["−3.50 ZAR", "10.00 ZAR", "13.50 ZAR", "−30.00 ZAR"], book.QuerySelectorAll(".stat-value").Select(Text));
        var said = book.QuerySelectorAll(".stat > .muted").Select(Text).ToList();
        Assert.Equal("lost in this window", said[0]);
        Assert.Equal("a month at today's rate: subscriptions don't cover the running costs yet", said[3]);
        // No months to list: no table with a lone total.
        Assert.Empty(book.QuerySelectorAll("table"));
    }

    [Fact]
    public void A_book_that_breaks_even_has_no_sign_and_isnt_called_a_loss()
    {
        var cut = Open(Statement(Book("USD", Nothing)));

        var book = cut.Find("section[aria-label='Financials in USD']");
        Assert.Equal(["0.00 USD", "0.00 USD", "0.00 USD", "0.00 USD"], book.QuerySelectorAll(".stat-value").Select(Text));
        Assert.Equal("left in this window", Text(book.QuerySelector(".stat > .muted")!));
        Assert.Contains("subscriptions cover the running costs", book.TextContent);
    }

    [Fact]
    public void Each_currency_is_a_section_of_its_own_under_its_name()
    {
        var cut = Open(Statement(Book("USD", Row(12, 100, 0, 0, 0)), Book("EUR", Row(12, 0, 0, 0, 300))));

        Assert.Equal(["Financials in USD", "Financials in EUR"], cut.FindAll("section[aria-label^='Financials in']").Select(s => s.GetAttribute("aria-label")));
        Assert.Equal(["USD", "EUR", "Costs"], Texts(cut, "h2"));
        Assert.DoesNotContain("Nothing has been earned or spent yet.", cut.Markup);
    }

    [Fact]
    public void Where_the_costs_went_names_each_category_with_its_amount_and_is_left_out_when_there_were_none()
    {
        var spent = Book("USD", Row(12, 0, 0, 0, 500)) with
        {
            CostsByCategory = [new FinancialCategory("hosting", 400), new FinancialCategory("legal", 99.5m), new FinancialCategory("snacks", 0.5m)]
        };
        var cut = Open(Statement(spent, Book("EUR", Nothing)));

        var usd = cut.Find("section[aria-label='Financials in USD']");
        Assert.Equal("Where the costs went", Text(usd.QuerySelector("h3")!));
        // A category this page has no name for is "Other".
        Assert.Equal(["Hosting 400.00 USD", "Legal and accounting 99.50 USD", "Other 0.50 USD"], usd.QuerySelectorAll(".bars li").Select(Text));
        // The longest bar is the whole width; the smallest can still be seen.
        Assert.Equal(["width:100%", "width:25%", "width:2%"], usd.QuerySelectorAll(".bar").Select(b => b.GetAttribute("style")!.Replace(" ", "", StringComparison.Ordinal)));
        Assert.DoesNotContain("Where the costs went", cut.Find("section[aria-label='Financials in EUR']").TextContent);
    }

    [Fact]
    public void The_window_is_twelve_months_until_another_is_picked()
    {
        var cut = Open(Statement());

        string Pressed() => string.Join(", ", cut.FindAll("[role=group][aria-label=Window] button").Select(b => $"{Text(b)}: {b.GetAttribute("aria-pressed")}"));
        Assert.Equal("3 months: false, 12 months: true, 24 months: false", Pressed());
        Assert.Equal(["months=12"], Service.Queries(Books));

        Service.Get(Books, Statement() with { From = new DateOnly(2026, 10, 1) });
        Button(cut, "3 months").Click();

        cut.WaitForAssertion(() => Assert.Contains("October 2026 to 7 December 2026", cut.Markup));
        Assert.Equal("3 months: true, 12 months: false, 24 months: false", Pressed());
        Assert.Equal(["months=12", "months=3"], Service.Queries(Books));
    }

    [Fact]
    public void The_note_on_how_its_worked_out_gives_the_fee_rate_and_says_when_affiliate_links_are_off()
    {
        var cut = Open(Statement() with { FeePercent = 3.5m, FeeFixed = 0.3m, AffiliatesOff = true });

        var note = Text(cut.FindAll("p.muted.small")[^1]);
        Assert.Contains("month the network reported the sale (affiliate links are switched off, so there is none).", note);
        Assert.Contains("Fees are an estimate, 3.5% of each payment plus 0.30, not the payment provider's bill.", note);
    }

    [Fact]
    public void With_affiliate_links_on_the_note_says_nothing_of_them_being_off()
    {
        var cut = Open(Statement());

        var note = Text(cut.FindAll("p.muted.small")[^1]);
        Assert.Contains("month the network reported the sale.", note);
        Assert.Contains("2.9% of each payment plus 0.30", note);
    }

    [Fact]
    public void Each_cost_is_listed_with_its_category_what_it_costs_how_often_and_when_it_runs()
    {
        var cut = Open(Statement(), Server, Domain, Logo);

        Assert.Equal(
        [
            "Server 4 cores | Hosting | 40.00 USD a month | since 1 Jan 2026 | Edit Delete",
            "Domain | Services | 12.00 USD a year | 1 Mar 2025 to 28 Feb 2027 | Edit Delete",
            "Logo | Marketing | 300.00 EUR once | 9 May 2026 | Edit Delete"
        ], CostRows(cut));
    }

    [Fact]
    public void Without_costs_there_is_no_table_only_the_form()
    {
        var cut = Open(Statement());

        Assert.Empty(cut.FindAll("table"));
        Assert.Equal(["Hosting", "Services", "Marketing", "Other"], cut.FindAll("#cost-category option").Select(Text));
        Assert.Equal("USD", cut.Find("#cost-currency").GetAttribute("value"));
        Assert.Equal("Add", Text(CostForm(cut).QuerySelector("button[type=submit]")!));
    }

    [Fact]
    public void Adding_a_cost_sends_what_was_typed_and_the_books_are_read_again()
    {
        var cut = Open(Statement());
        Service.On(HttpMethod.Post, Costs, _ => Service.Json(Server));

        Fill(cut, "Server", "40", "usd", "yearly", "2026-01-01");
        cut.Find("#cost-category").Change("services");
        cut.Find("#cost-ends").Change("2026-12-31");
        cut.Find("#cost-notes").Change("4 cores");
        Service.Get(Costs, new[] { Server });
        CostForm(cut).Submit();

        cut.WaitForAssertion(() => Assert.Equal("Added.", Text(CostForm(cut).QuerySelector("[role=status]")!)));
        Assert.Equal(new SaveCostItem("Server", "services", 40, "usd", "yearly", new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), "4 cores"),
            Sent<SaveCostItem>(Assert.Single(Service.Sent(HttpMethod.Post, Costs))));
        Assert.Equal(2, Reads(Books));
        Assert.Contains("Server 4 cores | Hosting | 40.00 USD a month", Assert.Single(CostRows(cut)));
        // The form is empty again for the next one.
        Assert.Null(cut.Find("#cost-name").GetAttribute("value"));
        Assert.Null(cut.Find("#cost-amount").GetAttribute("value"));
    }

    [Fact]
    public void A_cost_paid_once_has_a_day_and_no_end()
    {
        var cut = Open(Statement());
        Assert.Equal("From", Text(cut.Find("#cost-starts").ParentElement!));
        Assert.NotEmpty(cut.FindAll("#cost-ends"));

        cut.Find("#cost-recurrence").Change("once");

        Assert.Equal("On", Text(cut.Find("#cost-starts").ParentElement!));
        Assert.Empty(cut.FindAll("#cost-ends"));
    }

    [Fact]
    public void An_end_date_hidden_by_choosing_once_isnt_sent()
    {
        var cut = Open(Statement());
        Service.On(HttpMethod.Post, Costs, _ => Service.Json(Logo));

        Fill(cut, "Logo", "300", "EUR", starts: "2026-05-09");
        cut.Find("#cost-ends").Change("2026-12-31");
        cut.Find("#cost-recurrence").Change("once");
        CostForm(cut).Submit();

        cut.WaitForAssertion(() => Assert.Single(Service.Sent(HttpMethod.Post, Costs)));
        Assert.Null(Sent<SaveCostItem>(Service.Sent(HttpMethod.Post, Costs)[0]).EndsOn);
    }

    [Fact]
    public void A_new_cost_starts_in_the_currency_of_the_last_one()
    {
        var cut = Open(Statement(), Server, Logo);

        Assert.Equal("EUR", cut.Find("#cost-currency").GetAttribute("value"));
    }

    [Fact]
    public void Editing_a_cost_fills_the_form_with_it_and_saving_changes_that_cost()
    {
        var cut = Open(Statement(), Server, Domain);
        Service.On(HttpMethod.Put, $"{Costs}/{DomainId}", _ => Service.Json(Domain));

        cut.FindAll("section table tbody tr")[1].QuerySelectorAll("button").Single(b => Text(b) == "Edit").Click();

        Assert.Equal("Change a cost", CostForm(cut).GetAttribute("aria-label"));
        Assert.Equal("Change Domain", Text(CostForm(cut).QuerySelector("h3")!));
        Assert.Equal("Domain", cut.Find("#cost-name").GetAttribute("value"));
        Assert.Equal("2025-03-01", cut.Find("#cost-starts").GetAttribute("value"));
        Assert.Equal("2027-02-28", cut.Find("#cost-ends").GetAttribute("value"));
        Assert.Equal("Save", Text(CostForm(cut).QuerySelector("button[type=submit]")!));

        cut.Find("#cost-amount").Change("14.5");
        CostForm(cut).Submit();

        cut.WaitForAssertion(() => Assert.Equal("Saved.", Text(CostForm(cut).QuerySelector("[role=status]")!)));
        Assert.Equal(new SaveCostItem("Domain", "services", 14.5m, "USD", "yearly", new DateOnly(2025, 3, 1), new DateOnly(2027, 2, 28), null),
            Sent<SaveCostItem>(Assert.Single(Service.Sent(HttpMethod.Put, $"{Costs}/{DomainId}"))));
        Assert.Empty(Service.Sent(HttpMethod.Post, Costs));
        // Back to adding.
        Assert.Equal("Add a cost", CostForm(cut).GetAttribute("aria-label"));
        Assert.Equal(2, Reads(Books));
    }

    [Fact]
    public void Cancelling_an_edit_goes_back_to_an_empty_form_and_sends_nothing()
    {
        var cut = Open(Statement(), Server);

        Button(cut, "Edit").Click();
        Assert.Equal("Server", cut.Find("#cost-name").GetAttribute("value"));
        Button(cut, "Cancel").Click();

        Assert.Equal("Add a cost", Text(CostForm(cut).QuerySelector("h3")!));
        Assert.Null(cut.Find("#cost-name").GetAttribute("value"));
        Assert.DoesNotContain(Button(cut, "Edit"), cut.FindAll("button").Where(b => Text(b) == "Cancel"));
        Assert.DoesNotContain(Service.Calls, c => !c.StartsWith("GET ", StringComparison.Ordinal));
    }

    [Fact]
    public void A_save_the_service_doesnt_take_says_so_and_keeps_what_was_typed()
    {
        var cut = Open(Statement());
        Service.Fails(HttpMethod.Post, Costs, HttpStatusCode.NotFound);

        Fill(cut, "Server", "40");
        CostForm(cut).Submit();

        cut.WaitForAssertion(() => Assert.Equal(["That didn't go through: only admins can change costs, or it was deleted meanwhile."], Alerts(cut)));
        Assert.Equal("Server", cut.Find("#cost-name").GetAttribute("value"));
        Assert.Empty(CostForm(cut).QuerySelectorAll("[role=status]"));
        Assert.Equal(1, Reads(Books));
    }

    [Fact]
    public void A_cost_the_service_refuses_shows_its_reason_and_can_be_sent_again()
    {
        var cut = Open(Statement());
        Service.On(HttpMethod.Post, Costs, _ => StandInHttp.Json("""{"errors":{"cost":["A cost needs a three-letter currency."]}}""", HttpStatusCode.BadRequest));

        Fill(cut, "Server", "40", "DOLLARS");
        CostForm(cut).Submit();

        cut.WaitForAssertion(() => Assert.Equal(["A cost needs a three-letter currency."], Alerts(cut)));
        Assert.False(CostForm(cut).QuerySelector("button[type=submit]")!.HasAttribute("disabled"));

        Service.On(HttpMethod.Post, Costs, _ => Service.Json(Server));
        cut.Find("#cost-currency").Change("USD");
        CostForm(cut).Submit();

        cut.WaitForAssertion(() => Assert.Equal("Added.", Text(CostForm(cut).QuerySelector("[role=status]")!)));
        Assert.Empty(Alerts(cut));
        Assert.Equal(2, Service.Sent(HttpMethod.Post, Costs).Count);
    }

    [Fact]
    public void A_save_that_fails_says_so_under_the_form()
    {
        var cut = Open(Statement(), Server);
        Service.Fails(HttpMethod.Put, $"{Costs}/{ServerId}");

        Button(cut, "Edit").Click();
        CostForm(cut).Submit();

        cut.WaitForAssertion(() => Assert.Equal(["Something went wrong on our side. Please try again."], Alerts(cut)));
        // Still the edit, with nothing lost.
        Assert.Equal("Change Server", Text(CostForm(cut).QuerySelector("h3")!));
        Assert.Equal("40", cut.Find("#cost-amount").GetAttribute("value"));
    }

    [Fact]
    public void Deleting_a_cost_asks_first_and_keeping_it_sends_nothing()
    {
        var cut = Open(Statement(), Server, Domain);

        cut.FindAll("section table tbody tr")[0].QuerySelectorAll("button").Single(b => Text(b) == "Delete").Click();

        // Only the one asked about.
        Assert.Equal(["Server 4 cores | Hosting | 40.00 USD a month | since 1 Jan 2026 | Edit Delete it Keep", "Domain | Services | 12.00 USD a year | 1 Mar 2025 to 28 Feb 2027 | Edit Delete"],
            CostRows(cut));

        Button(cut, "Keep").Click();

        Assert.EndsWith("Edit Delete", CostRows(cut)[0]);
        Assert.DoesNotContain(Service.Calls, c => c.StartsWith("DELETE ", StringComparison.Ordinal));
    }

    [Fact]
    public void Deleting_a_cost_for_good_removes_it_and_reads_the_books_again()
    {
        var cut = Open(Statement(), Server, Domain);

        cut.FindAll("section table tbody tr")[0].QuerySelectorAll("button").Single(b => Text(b) == "Delete").Click();
        Service.Get(Costs, new[] { Domain });
        Button(cut, "Delete it").Click();

        cut.WaitForAssertion(() => Assert.Equal("Deleted Server.", Text(CostForm(cut).QuerySelector("[role=status]")!)));
        Assert.Contains($"DELETE {Costs}/{ServerId}", Service.Calls);
        Assert.StartsWith("Domain", Assert.Single(CostRows(cut)));
        Assert.Equal(2, Reads(Books));
    }

    [Fact]
    public void Deleting_the_cost_being_edited_empties_the_form()
    {
        var cut = Open(Statement(), Server);

        Button(cut, "Edit").Click();
        Button(cut, "Delete").Click();
        Service.Get(Costs, Array.Empty<CostItem>());
        Button(cut, "Delete it").Click();

        cut.WaitForAssertion(() => Assert.Equal("Deleted Server.", Text(CostForm(cut).QuerySelector("[role=status]")!)));
        Assert.Equal("Add a cost", Text(CostForm(cut).QuerySelector("h3")!));
        Assert.Null(cut.Find("#cost-name").GetAttribute("value"));
    }

    [Fact]
    public void A_delete_that_fails_says_so_and_the_cost_stays()
    {
        var cut = Open(Statement(), Server);
        Service.Fails(HttpMethod.Delete, $"{Costs}/{ServerId}");

        Button(cut, "Delete").Click();
        Button(cut, "Delete it").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Something went wrong on our side. Please try again."], Alerts(cut)));
        Assert.StartsWith("Server", Assert.Single(CostRows(cut)));
        Assert.Empty(CostForm(cut).QuerySelectorAll("[role=status]"));
        Assert.False(Button(cut, "Delete it").HasAttribute("disabled"));
    }

    [Fact]
    public void When_the_books_cant_be_read_it_says_so_and_trying_again_reads_them()
    {
        SignIn();
        Service.Fails(HttpMethod.Get, Books);
        var cut = Render<FinancialsPage>();

        cut.WaitForAssertion(() => Assert.Equal(["Something went wrong on our side. Please try again."], Alerts(cut)));
        Assert.DoesNotContain("Loading…", cut.Markup);
        Assert.DoesNotContain("Only admins", cut.Markup);
        Assert.Empty(cut.FindAll("form"));

        Service.Get(Books, Statement());
        Service.Get(Costs, new[] { Server });
        Button(cut, "Try again").Click();

        cut.WaitForAssertion(() => Assert.StartsWith("Server", Assert.Single(CostRows(cut))));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void When_the_costs_cant_be_read_it_says_so_and_trying_again_reads_them()
    {
        SignIn();
        Service.Get(Books, Statement());
        Service.Fails(HttpMethod.Get, Costs);
        var cut = Render<FinancialsPage>();

        cut.WaitForAssertion(() => Assert.Equal(["Something went wrong on our side. Please try again."], Alerts(cut)));

        Service.Get(Costs, new[] { Server });
        Button(cut, "Try again").Click();

        cut.WaitForAssertion(() => Assert.StartsWith("Server", Assert.Single(CostRows(cut))));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void Without_a_connection_it_says_to_check_it()
    {
        SignIn();
        Service.Unreachable = true;
        var cut = Render<FinancialsPage>();

        cut.WaitForAssertion(() => Assert.Equal(["Can't connect right now. Check your connection."], Alerts(cut)));
    }

    [Fact]
    public void A_reload_that_fails_after_a_change_keeps_the_page_and_its_forms_under_the_error()
    {
        var cut = Open(Statement(Book("USD", Row(12, 100, 0, 0, 0))), Server);
        Service.On(HttpMethod.Post, Costs, _ => Service.Json(Domain));
        Service.Fails(HttpMethod.Get, Books);

        Fill(cut, "Domain", "12");
        CostForm(cut).Submit();

        cut.WaitForAssertion(() => Assert.Equal(["Something went wrong on our side. Please try again."], Alerts(cut)));
        Assert.Equal("Added.", Text(CostForm(cut).QuerySelector("[role=status]")!));
        Assert.NotEmpty(cut.FindAll("section[aria-label='Financials in USD']"));
    }

    [Fact]
    public void A_window_that_cant_be_read_doesnt_leave_the_last_windows_figures_under_its_button()
    {
        var cut = Open(Statement(Book("USD", Row(12, 100, 0, 0, 0))));
        Service.Fails(HttpMethod.Get, Books);

        Button(cut, "3 months").Click();

        cut.WaitForAssertion(() => Assert.Single(Alerts(cut)));
        Assert.Equal("true", Button(cut, "3 months").GetAttribute("aria-pressed"));
        // Twelve months' figures aren't three months'.
        Assert.DoesNotContain("January 2026 to 7 December 2026", cut.Markup);
        Assert.Empty(cut.FindAll("section[aria-label='Financials in USD']"));
    }

    [Fact]
    public void The_payment_provider_isnt_on_the_page_when_neither_its_settings_nor_the_rate_can_be_read()
    {
        var cut = Open(Statement());

        Assert.DoesNotContain("Payment provider", Texts(cut, "h2"));
        Assert.Contains($"GET {Settings}", Service.Calls);
        Assert.Contains($"GET {Fees}", Service.Calls);
    }

    [Fact]
    public void With_no_provider_chosen_it_says_plans_arent_being_sold()
    {
        var cut = OpenWith(Payments());

        Assert.Equal("Plans aren't being sold. No provider is chosen. Set in the deployment's configuration.", Text(cut.Find(".payment-provider p[role=status]")));
        Assert.Equal(["None: don't sell plans", "Stripe", "Polar", "the test provider (development only)"], cut.FindAll("#payment-provider option").Select(Text));
        // Nothing of Stripe's or Polar's until one is chosen, and nothing to go back to.
        Assert.Empty(cut.FindAll("#stripe-secret-key"));
        Assert.DoesNotContain("Polar is the seller of record", cut.Markup);
        Assert.DoesNotContain("Go back to configuration", cut.Markup);
        Assert.DoesNotContain("Last saved", cut.Markup);
        // The rate couldn't be read: its form is left out.
        Assert.Empty(cut.FindAll("#fee-percent"));
    }

    [Fact]
    public void A_provider_that_still_needs_something_says_what()
    {
        var cut = OpenWith(Payments("stripe", "settings") with { Missing = ["A secret key.", "A webhook signing secret."] });

        var status = cut.Find(".payment-provider p[role=status]");
        Assert.Equal("Stripe is chosen, but plans can't be bought yet. Still needed: A secret key. A webhook signing secret. Set in these settings.", Text(status));
        Assert.Contains("notice", status.ClassList);
    }

    [Fact]
    public void A_provider_with_all_it_needs_says_plans_are_sold_through_it()
    {
        var cut = OpenWith(Payments("test"));

        var status = cut.Find(".payment-provider p[role=status]");
        Assert.Equal("Plans are sold through the test provider (development only). Set in the deployment's configuration.", Text(status));
        Assert.DoesNotContain("notice", status.ClassList);
    }

    [Fact]
    public void Stripes_fields_say_where_each_key_is_set_and_where_to_send_webhooks()
    {
        var cut = OpenWith(Payments("stripe", "settings", secretKey: "settings", webhookSecret: "configuration") with
        {
            WebhookUrls = new Dictionary<string, string> { ["stripe"] = "https://pay.test/hooks/stripe" },
            ReturnUrl = "https://tv.example/settings/plan",
            StripePortalUrl = "https://billing.stripe.com/p/login/abc",
            StripePortalUrlFrom = "settings",
            HasStored = true,
            UpdatedAtUtc = new DateTime(2026, 11, 3, 9, 5, 0, DateTimeKind.Utc),
            UpdatedBy = "ann"
        });

        var form = ProviderForm(cut);
        Assert.StartsWith("Stripe secret key (set here)", Text(cut.Find("#stripe-secret-key").ParentElement!));
        Assert.StartsWith("Stripe webhook signing secret (set in the deployment's configuration)", Text(cut.Find("#stripe-webhook-secret").ParentElement!));
        Assert.Equal("Leave empty to keep the one in force", cut.Find("#stripe-secret-key").GetAttribute("placeholder"));
        // A key never comes back: the field is empty whatever is set.
        Assert.Null(cut.Find("#stripe-secret-key").GetAttribute("value"));
        Assert.Equal("https://billing.stripe.com/p/login/abc", cut.Find("#stripe-portal").GetAttribute("value"));
        Assert.Contains("In Stripe, send webhooks to https://pay.test/hooks/stripe. Buyers come back to https://tv.example/settings/plan.", Text(form));
        Assert.Contains("Last saved 3 Nov 2026, 09:05 UTC by ann.", Text(form));
        Assert.DoesNotContain("Keys can't be saved here", Text(form));
        Assert.DoesNotContain("can't be read any more", Text(form));
    }

    [Fact]
    public void Stripes_fields_without_keys_say_not_set_and_what_a_key_looks_like()
    {
        var cut = OpenWith(Payments("stripe") with { StripePortalUrl = "https://billing.stripe.com/p/login/abc", StripePortalUrlFrom = "configuration", UpdatedAtUtc = new DateTime(2026, 11, 3) });

        var form = ProviderForm(cut);
        Assert.StartsWith("Stripe secret key (not set)", Text(cut.Find("#stripe-secret-key").ParentElement!));
        Assert.Equal("sk_live_… or sk_test_…", cut.Find("#stripe-secret-key").GetAttribute("placeholder"));
        Assert.Equal("whsec_…", cut.Find("#stripe-webhook-secret").GetAttribute("placeholder"));
        // The portal link in the form is the one set here, not the configured one.
        Assert.Null(cut.Find("#stripe-portal").GetAttribute("value"));
        Assert.Contains("In Stripe, send webhooks to Financials' /api/v1/payments/webhooks/stripe (README, Payments).", Text(form));
        Assert.DoesNotContain("Buyers come back to", Text(form));
        Assert.Contains("Last saved 3 Nov 2026, 00:00 UTC.", Text(form));
    }

    [Fact]
    public void A_deployment_that_cant_keep_keys_says_so_and_doesnt_take_them()
    {
        var cut = OpenWith(Payments("stripe") with { CanStoreSecrets = false, KeysUnreadable = true });

        Assert.True(cut.Find("#stripe-secret-key").HasAttribute("disabled"));
        Assert.True(cut.Find("#stripe-webhook-secret").HasAttribute("disabled"));
        Assert.False(cut.Find("#stripe-portal").HasAttribute("disabled"));
        Assert.Contains("Keys can't be saved here: this deployment has no key to encrypt them with (PAYMENT_SETTINGS_KEY).", Text(ProviderForm(cut)));
        Assert.Contains("A key saved here can't be read any more", Text(ProviderForm(cut)));
    }

    [Fact]
    public void Choosing_a_provider_shows_what_it_needs_before_anything_is_saved()
    {
        var cut = OpenWith(Payments() with { WebhookUrls = new Dictionary<string, string> { ["polar"] = "https://pay.test/hooks/polar" } });

        cut.Find("#payment-provider").Change("stripe");
        Assert.NotEmpty(cut.FindAll("#stripe-secret-key"));
        Assert.DoesNotContain("Polar is the seller of record", cut.Markup);

        cut.Find("#payment-provider").Change("polar");
        Assert.Empty(cut.FindAll("#stripe-secret-key"));
        Assert.Contains("Polar is the seller of record", cut.Markup);
        Assert.Contains("In Polar, send webhooks to https://pay.test/hooks/polar.", Text(ProviderForm(cut)));
        Assert.DoesNotContain(Service.Calls, c => !c.StartsWith("GET ", StringComparison.Ordinal));
    }

    [Fact]
    public void Saving_the_provider_sends_only_what_changed_and_shows_what_is_now_in_force()
    {
        var cut = OpenWith(Payments());
        Service.On(HttpMethod.Put, Settings, _ => Service.Json(Payments("stripe", "settings", secretKey: "settings") with { HasStored = true, Missing = ["A webhook signing secret."] }));

        cut.Find("#payment-provider").Change("stripe");
        cut.Find("#stripe-secret-key").Change("sk_test_123");
        ProviderForm(cut).Submit();

        cut.WaitForAssertion(() => Assert.Equal("Saved.", Text(ProviderForm(cut).QuerySelector("[role=status]")!)));
        Assert.Equal(new SavePaymentSettings("stripe", "sk_test_123", null, null), Sent<SavePaymentSettings>(Assert.Single(Service.Sent(HttpMethod.Put, Settings))));
        Assert.StartsWith("Stripe is chosen, but plans can't be bought yet. Still needed: A webhook signing secret.", Text(cut.Find(".payment-provider p[role=status]")));
        // The key typed is gone from the page once it is kept.
        Assert.Null(cut.Find("#stripe-secret-key").GetAttribute("value"));
        Assert.StartsWith("Stripe secret key (set here)", Text(cut.Find("#stripe-secret-key").ParentElement!));
        Assert.Contains("Go back to configuration", cut.Markup);
    }

    [Fact]
    public void Saving_with_nothing_changed_sends_nothing_to_change()
    {
        var cut = OpenWith(Payments("stripe", secretKey: "configuration") with { StripePortalUrl = "https://billing.stripe.com/p/login/abc", StripePortalUrlFrom = "settings" });
        Service.On(HttpMethod.Put, Settings, _ => Service.Json(Payments("stripe")));

        ProviderForm(cut).Submit();

        cut.WaitForAssertion(() => Assert.Single(Service.Sent(HttpMethod.Put, Settings)));
        Assert.Equal(new SavePaymentSettings(null, null, null, null), Sent<SavePaymentSettings>(Service.Sent(HttpMethod.Put, Settings)[0]));
    }

    [Fact]
    public void Emptying_the_portal_link_set_here_sends_it_empty_and_choosing_no_provider_sends_none()
    {
        var cut = OpenWith(Payments("stripe", "settings") with { StripePortalUrl = "https://billing.stripe.com/p/login/abc", StripePortalUrlFrom = "settings" });
        Service.On(HttpMethod.Put, Settings, _ => Service.Json(Payments()));

        cut.Find("#stripe-portal").Change("");
        cut.Find("#payment-provider").Change("");
        ProviderForm(cut).Submit();

        cut.WaitForAssertion(() => Assert.Single(Service.Sent(HttpMethod.Put, Settings)));
        Assert.Equal(new SavePaymentSettings("", null, null, ""), Sent<SavePaymentSettings>(Service.Sent(HttpMethod.Put, Settings)[0]));
        cut.WaitForAssertion(() => Assert.StartsWith("Plans aren't being sold.", Text(cut.Find(".payment-provider p[role=status]"))));
    }

    [Fact]
    public void Keys_typed_and_then_hidden_by_choosing_another_provider_arent_sent()
    {
        var cut = OpenWith(Payments());
        Service.On(HttpMethod.Put, Settings, _ => Service.Json(Payments("polar", "settings")));

        cut.Find("#payment-provider").Change("stripe");
        cut.Find("#stripe-secret-key").Change("sk_test_123");
        cut.Find("#stripe-webhook-secret").Change("whsec_123");
        cut.Find("#payment-provider").Change("polar");
        ProviderForm(cut).Submit();

        cut.WaitForAssertion(() => Assert.Single(Service.Sent(HttpMethod.Put, Settings)));
        Assert.Equal(new SavePaymentSettings("polar", null, null, null), Sent<SavePaymentSettings>(Service.Sent(HttpMethod.Put, Settings)[0]));
    }

    [Fact]
    public void A_provider_save_the_service_doesnt_take_says_only_admins_can()
    {
        var cut = OpenWith(Payments(), new FeeSettings(2.9m, 0.3m, false));
        Service.Fails(HttpMethod.Put, Settings, HttpStatusCode.NotFound);

        cut.Find("#payment-provider").Change("test");
        ProviderForm(cut).Submit();

        cut.WaitForAssertion(() => Assert.Equal(["That didn't go through: only admins can change this."], Alerts(cut)));
        // Said in the provider's form, not the rate's.
        Assert.NotEmpty(ProviderForm(cut).QuerySelectorAll("[role=alert]"));
        Assert.Empty(FeesForm(cut).QuerySelectorAll("[role=alert]"));
        Assert.Empty(ProviderForm(cut).QuerySelectorAll("[role=status]"));
    }

    [Fact]
    public void A_provider_save_that_fails_gives_the_services_reason_and_can_be_sent_again()
    {
        var cut = OpenWith(Payments());
        Service.On(HttpMethod.Put, Settings, _ => StandInHttp.Json("""{"detail":"A Stripe secret key starts with sk_."}""", HttpStatusCode.BadRequest));

        cut.Find("#payment-provider").Change("stripe");
        cut.Find("#stripe-secret-key").Change("oops");
        ProviderForm(cut).Submit();

        cut.WaitForAssertion(() => Assert.Equal(["A Stripe secret key starts with sk_."], Alerts(cut)));
        Assert.Equal("oops", cut.Find("#stripe-secret-key").GetAttribute("value"));

        Service.On(HttpMethod.Put, Settings, _ => Service.Json(Payments("stripe", "settings", secretKey: "settings")));
        cut.Find("#stripe-secret-key").Change("sk_test_123");
        ProviderForm(cut).Submit();

        cut.WaitForAssertion(() => Assert.Equal("Saved.", Text(ProviderForm(cut).QuerySelector("[role=status]")!)));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void Checking_Google_Play_asks_only_when_pressed_and_says_what_each_product_lacks()
    {
        const string Check = "financials/api/v1/admin/payments/stores/googleplay/check";
        Service.Get(Check, new StoreCheck(true, false, "Not every subscription is in the Play Console with an active base plan.",
            [new("plus_month", "ready"), new("plus_year", "no-active-base-plan"), new("family_month", "missing")]));
        var cut = OpenWith(Payments("polar"));
        var panel = cut.Find("[aria-label='Google Play']");
        Assert.Equal(0, Reads(Check));
        Assert.Empty(panel.QuerySelectorAll("[role=status]"));

        panel.QuerySelector("button")!.Click();

        cut.WaitForAssertion(() => Assert.Equal(
            "Not ready to sell. Not every subscription is in the Play Console with an active base plan.",
            Text(cut.Find("[aria-label='Google Play'] [role=status]"))));
        Assert.Equal(
            ["plus_month: ready", "plus_year: in the Play Console, but with no active base plan", "family_month: not in the Play Console"],
            cut.FindAll("[aria-label='Google Play'] li").Select(Text));
        Assert.Equal(1, Reads(Check));
    }

    [Fact]
    public void A_Google_Play_that_is_ready_or_not_set_up_says_so_and_a_refused_check_says_only_admins_can()
    {
        const string Check = "financials/api/v1/admin/payments/stores/googleplay/check";
        var cut = OpenWith(Payments("polar"));
        IElement Panel() => cut.Find("[aria-label='Google Play']");

        // Not an admin as far as the service is concerned: it answers 404, which the client reads as nothing.
        Panel().QuerySelector("button")!.Click();
        cut.WaitForAssertion(() => Assert.Contains("only admins can ask", Panel().TextContent, StringComparison.Ordinal));

        Service.Get(Check, new StoreCheck(false, false, "The app's package and a service account's key aren't both set.", []));
        Panel().QuerySelector("button")!.Click();
        cut.WaitForAssertion(() => Assert.StartsWith("Not set up.", Text(Panel().QuerySelector("[role=status]")!), StringComparison.Ordinal));
        Assert.DoesNotContain("only admins", Panel().TextContent, StringComparison.Ordinal);

        Service.Get(Check, new StoreCheck(true, true, null, [new("plus_month", "ready")]));
        Panel().QuerySelector("button")!.Click();
        cut.WaitForAssertion(() => Assert.Equal("Ready to sell.", Text(Panel().QuerySelector("[role=status]")!)));
    }

    [Fact]
    public void Going_back_to_configuration_asks_first_then_deletes_what_was_set_here()
    {
        var cut = OpenWith(Payments("stripe", "settings", secretKey: "settings") with { HasStored = true });
        Service.On(HttpMethod.Delete, Settings, _ => Service.Json(Payments()));

        Button(cut, "Go back to configuration").Click();
        Assert.DoesNotContain(Service.Calls, c => c.StartsWith("DELETE ", StringComparison.Ordinal));
        Button(cut, "Cancel").Click();
        Assert.DoesNotContain(cut.FindAll("button"), b => Text(b) == "Yes, delete what was set here");

        Button(cut, "Go back to configuration").Click();
        Button(cut, "Yes, delete what was set here").Click();

        cut.WaitForAssertion(() => Assert.Equal("The deployment's configuration is in force again.", Text(ProviderForm(cut).QuerySelector("[role=status]")!)));
        Assert.Single(Service.Calls, c => c == $"DELETE {Settings}");
        Assert.StartsWith("Plans aren't being sold.", Text(cut.Find(".payment-provider p[role=status]")));
        Assert.DoesNotContain("Go back to configuration", cut.Markup);
        Assert.Empty(cut.FindAll("#stripe-secret-key"));
    }

    [Fact]
    public void A_clear_that_fails_says_so_and_leaves_the_settings_as_they_were()
    {
        var cut = OpenWith(Payments("stripe", "settings") with { HasStored = true });
        Service.Fails(HttpMethod.Delete, Settings);

        Button(cut, "Go back to configuration").Click();
        Button(cut, "Yes, delete what was set here").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Something went wrong on our side. Please try again."], Alerts(cut)));
        Assert.StartsWith("Plans are sold through Stripe.", Text(cut.Find(".payment-provider p[role=status]")));
        Assert.False(Button(cut, "Go back to configuration").HasAttribute("disabled"));
    }

    [Fact]
    public void The_rate_alone_is_shown_when_the_providers_settings_cant_be_read()
    {
        Service.Fails(HttpMethod.Get, Settings);
        var cut = OpenWith(null, new FeeSettings(2.9m, 0.3m, false));

        Assert.Equal("The provider's settings couldn't be fetched just now. The fee rate can still be changed.", Text(cut.Find(".payment-provider p[role=status]")));
        Assert.Empty(cut.FindAll("#payment-provider"));
        Assert.Equal("2.9", cut.Find("#fee-percent").GetAttribute("value"));
        Assert.Equal("0.3", cut.Find("#fee-fixed").GetAttribute("value"));
        // The statement's own error notice has nothing to say of it.
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void The_configured_rate_is_called_that_and_has_nothing_to_go_back_to()
    {
        var cut = OpenWith(Payments(), new FeeSettings(2.9m, 0.3m, false));

        Assert.Contains("The fee estimate above uses it. This is the configured rate.", Text(FeesForm(cut)));
        Assert.DoesNotContain(cut.FindAll("button"), b => Text(b) == "Use the configured rate");
    }

    [Fact]
    public void Saving_the_rate_sends_it_and_the_statement_is_worked_out_again()
    {
        var cut = OpenWith(Payments(), new FeeSettings(2.9m, 0.3m, false));
        Service.On(HttpMethod.Put, Fees, _ => Service.Json(new FeeSettings(3.5m, 0.25m, true)));
        Service.Get(Books, Statement() with { FeePercent = 3.5m, FeeFixed = 0.25m });

        cut.Find("#fee-percent").Change("3.5");
        cut.Find("#fee-fixed").Change("0.25");
        FeesForm(cut).Submit();

        cut.WaitForAssertion(() => Assert.Contains("3.5% of each payment plus 0.25", cut.Markup));
        Assert.Equal("Saved.", Text(FeesForm(cut).QuerySelector("[role=status]")!));
        Assert.Equal(new FeeSettings(3.5m, 0.25m, false), Sent<FeeSettings>(Assert.Single(Service.Sent(HttpMethod.Put, Fees))));
        Assert.Equal(2, Reads(Books));
        Assert.DoesNotContain("This is the configured rate.", Text(FeesForm(cut)));
        Assert.Contains(cut.FindAll("button"), b => Text(b) == "Use the configured rate");
        // Said in the rate's form, not the provider's.
        Assert.Empty(ProviderForm(cut).QuerySelectorAll("[role=status]"));
    }

    [Fact]
    public void Going_back_to_the_configured_rate_deletes_the_one_set_here()
    {
        var cut = OpenWith(Payments(), new FeeSettings(3.5m, 0.25m, true));
        Service.On(HttpMethod.Delete, Fees, _ => Service.Json(new FeeSettings(2.9m, 0.3m, false)));

        Button(cut, "Use the configured rate").Click();

        cut.WaitForAssertion(() => Assert.Equal("The configured rate is in force again.", Text(FeesForm(cut).QuerySelector("[role=status]")!)));
        Assert.Single(Service.Calls, c => c == $"DELETE {Fees}");
        Assert.Equal("2.9", cut.Find("#fee-percent").GetAttribute("value"));
        Assert.Equal("0.3", cut.Find("#fee-fixed").GetAttribute("value"));
        Assert.DoesNotContain(cut.FindAll("button"), b => Text(b) == "Use the configured rate");
        Assert.Equal(2, Reads(Books));
    }

    [Fact]
    public void A_rate_the_service_refuses_shows_its_reason_under_the_rate_and_the_statement_isnt_read_again()
    {
        var cut = OpenWith(Payments(), new FeeSettings(2.9m, 0.3m, false));
        Service.On(HttpMethod.Put, Fees, _ => StandInHttp.Json("""{"errors":{"fees":["The fee is between 0 and 30 percent."]}}""", HttpStatusCode.BadRequest));

        cut.Find("#fee-percent").Change("31");
        FeesForm(cut).Submit();

        cut.WaitForAssertion(() => Assert.Equal(["The fee is between 0 and 30 percent."], Alerts(cut)));
        Assert.NotEmpty(FeesForm(cut).QuerySelectorAll("[role=alert]"));
        Assert.Empty(ProviderForm(cut).QuerySelectorAll("[role=alert]"));
        Assert.Equal("31", cut.Find("#fee-percent").GetAttribute("value"));
        Assert.Equal(1, Reads(Books));
        Assert.False(FeesForm(cut).QuerySelector("button[type=submit]")!.HasAttribute("disabled"));
    }

    [Fact]
    public void A_rate_the_service_doesnt_take_says_only_admins_can()
    {
        var cut = OpenWith(Payments(), new FeeSettings(3.5m, 0.25m, true));
        Service.Fails(HttpMethod.Delete, Fees, HttpStatusCode.NotFound);

        Button(cut, "Use the configured rate").Click();

        cut.WaitForAssertion(() => Assert.Equal(["That didn't go through: only admins can change this."], Alerts(cut)));
        Assert.Equal("3.5", cut.Find("#fee-percent").GetAttribute("value"));
        Assert.Equal(1, Reads(Books));
    }
}
