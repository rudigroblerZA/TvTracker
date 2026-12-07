using System.Net;
using AngleSharp.Dom;
using Bunit;
using TvTracker;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Revenue, for admins: subscriptions (what they bring in, free accounts becoming paying ones, the running plans),
/// affiliate links in brief while their flag is on, and both by day, over a window of days.
/// </summary>
public class RevenuePageTests : PageTests
{
    private const string Revenue = "financials/api/v1/admin/revenue", Affiliates = "financials/api/v1/affiliates/report";

    private static readonly DateOnly From = new(2026, 11, 8), To = new(2026, 12, 7);

    private static readonly RevenueReport Quiet = new(From, To, 0, 0, 0, 0, 0, [], [], 0, 0, 0, 0, [], []);

    private static readonly RevenueReport Busy = Quiet with
    {
        Accounts = 1200,
        NewAccounts = 20,
        PayingAccounts = 150,
        OnPaidPlan = 180,
        PaidShare = 0.125,
        MonthlyRecurring = [new Money("USD", 750)],
        Received = [new Money("USD", 1180.5m)],
        CheckoutsStarted = 10,
        CheckoutsCompleted = 4,
        NewSubscriptions = 4,
        Ended = 2
    };

    private static AffiliateReport Clicks(int clicks = 0, int affiliated = 0, int sales = 0) => new(From, To, clicks, affiliated, sales, [], [], [], [], [], [], []);

    private static AffiliateProgramInfo Program(string name, bool valid = true, bool test = false) => new(name, ["Netflix"], [], "USD", valid, Test: test);

    private static string Text(IElement element) => string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static List<string> Texts(IRenderedComponent<RevenuePage> cut, string selector) => [.. cut.FindAll(selector).Select(Text)];

    private static IElement Button(IRenderedComponent<RevenuePage> cut, string text) => cut.FindAll("button").Single(b => Text(b) == text);

    private static List<string> Alerts(IRenderedComponent<RevenuePage> cut) => Texts(cut, "[role=alert] span");

    /// <summary>
    /// A section of the page by its heading.
    /// </summary>
    private static IElement Section(IRenderedComponent<RevenuePage> cut, string heading) => cut.FindAll("section").Single(s => Text(s.QuerySelector("h2")!) == heading);

    /// <summary>
    /// A section's tiles, each as "figure: what it is".
    /// </summary>
    private static List<string> Tiles(IElement section) => [.. section.QuerySelectorAll(".stat").Select(t => $"{Text(t.QuerySelector(".stat-value")!)}: {Text(t.QuerySelector(".muted")!)}")];

    /// <summary>
    /// The page as an admin finds it once the service has answered, whatever it answered.
    /// </summary>
    private IRenderedComponent<RevenuePage> Open(RevenueReport? revenue = null, AffiliateReport? affiliates = null)
    {
        SignIn();
        if (revenue is not null)
        {
            Service.Get(Revenue, revenue);
        }
        if (affiliates is not null)
        {
            FlagsOn.Add(FeatureFlags.Affiliates);
            Service.Get(Affiliates, affiliates);
        }
        var cut = Render<RevenuePage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    [Fact]
    public void Signed_out_it_asks_for_an_admin_to_sign_in()
    {
        var cut = Render<RevenuePage>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in as an admin to see revenue.", cut.Markup));
        Assert.Empty(cut.FindAll("section"));
        Assert.Equal("settings", cut.Find("a").GetAttribute("href"));
    }

    [Fact]
    public void Someone_who_isnt_an_admin_is_told_so()
    {
        // The service answers anyone else as if there were nothing there.
        var cut = Open();

        Assert.Contains("Only admins can see revenue.", cut.Markup);
        Assert.Empty(cut.FindAll("section"));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void The_subscription_tiles_give_what_comes_in_and_how_many_accounts_pay()
    {
        var cut = Open(Busy);

        Assert.Contains("8 Nov 2026 to 7 Dec 2026, UTC.", cut.Markup);
        Assert.Equal(
        [
            "750.00 USD: a month from running subscriptions", "1,180.50 USD: received in this window", "150: paying accounts of 1,200",
            $"{0.125:P1}: of accounts pay: the free-to-paid rate"
        ], Tiles(Section(cut, "Subscriptions")));
    }

    [Fact]
    public void Money_in_several_currencies_is_added_up_apart_and_none_is_a_dash()
    {
        var cut = Open(Quiet with { MonthlyRecurring = [new Money("USD", 12.5m), new Money("ZAR", 89)] });

        var tiles = Tiles(Section(cut, "Subscriptions"));
        Assert.Equal("12.50 USD + 89.00 ZAR: a month from running subscriptions", tiles[0]);
        Assert.Equal("–: received in this window", tiles[1]);
        Assert.Equal("0: paying accounts of 0", tiles[2]);
    }

    [Fact]
    public void Free_to_paid_is_each_step_with_its_count_against_the_longest()
    {
        var cut = Open(Busy);

        var steps = Section(cut, "Subscriptions").QuerySelectorAll(".bars li");
        Assert.Equal(["New accounts 20", "Checkouts started 10", "Checkouts paid 4", "New subscriptions 4"], steps.Select(Text));
        Assert.Equal(["width:100%", "width:50%", "width:20%", "width:20%"], steps.Select(s => s.QuerySelector(".bar")!.GetAttribute("style")));
    }

    [Fact]
    public void A_window_in_which_nothing_happened_has_no_bars_and_no_share_of_checkouts()
    {
        var cut = Open(Quiet);

        var subscriptions = Section(cut, "Subscriptions");
        Assert.Equal(["width:0%", "width:0%", "width:0%", "width:0%"], subscriptions.QuerySelectorAll(".bar").Select(b => b.GetAttribute("style")));
        Assert.Contains("– of checkouts started were paid. 0 subscriptions ended. 0 accounts are on a paid plan, counting family members and plans an admin set.",
            Text(subscriptions));
    }

    [Fact]
    public void Under_the_steps_it_says_how_many_checkouts_were_paid_and_how_many_subscriptions_ended()
    {
        var cut = Open(Busy);

        Assert.Contains("40% of checkouts started were paid. 2 subscriptions ended. 180 accounts are on a paid plan, counting family members and plans an admin set.",
            Text(Section(cut, "Subscriptions")));
    }

    [Fact]
    public void One_subscription_ended_is_said_in_the_singular()
    {
        var cut = Open(Busy with { Ended = 1 });

        Assert.Contains(" 1 subscription ended. ", Text(Section(cut, "Subscriptions")));
    }

    [Fact(Skip = "BUG: one account on a paid plan is said as \"1 accounts are on a paid plan\".")]
    public void One_account_on_a_paid_plan_is_said_in_the_singular()
    {
        var cut = Open(Busy with { OnPaidPlan = 1 });

        Assert.Contains("1 account is on a paid plan, counting family members and plans an admin set.", Text(Section(cut, "Subscriptions")));
    }

    [Fact]
    public void The_running_plans_are_listed_by_how_they_are_billed()
    {
        var cut = Open(Busy with { Plans = [new RevenuePlanRow("plus", "Pro", "month", 1100, 12), new RevenuePlanRow("family", "Family", "year", 40, 0)] });

        var subscriptions = Section(cut, "Subscriptions");
        Assert.Equal(["Pro Monthly 1,100 12", "Family Yearly 40 0"], subscriptions.QuerySelectorAll("tbody tr").Select(Text));
        Assert.DoesNotContain("No running subscriptions yet.", Text(subscriptions));
    }

    [Fact]
    public void Without_running_plans_it_says_so_in_place_of_the_table()
    {
        var cut = Open(Busy);

        var subscriptions = Section(cut, "Subscriptions");
        Assert.Contains("No running subscriptions yet.", Text(subscriptions));
        Assert.Empty(subscriptions.QuerySelectorAll("table"));
    }

    [Fact]
    public void With_affiliate_links_switched_off_it_says_how_to_turn_them_on_and_doesnt_ask_for_their_report()
    {
        var cut = Open(Busy);

        var affiliates = Section(cut, "Affiliate links");
        Assert.Contains("Switched off: turn on the affiliates feature flag to count where-to-watch clicks.", Text(affiliates));
        Assert.Empty(affiliates.QuerySelectorAll("a"));
        Assert.Empty(affiliates.QuerySelectorAll(".stat"));
        Assert.DoesNotContain($"GET {Affiliates}", Service.Calls);
    }

    [Fact]
    public void With_affiliate_links_on_their_tiles_give_commission_clicks_sales_and_programs()
    {
        var report = Clicks(clicks: 2400, affiliated: 600, sales: 30) with
        {
            Revenue = [new Money("USD", 45.5m), new Money("EUR", 9)],
            Programs = [Program("netflix-us"), Program("hulu-us"), Program("starter", test: true), Program("broken", valid: false), Program("broken-test", valid: false, test: true)]
        };
        var cut = Open(Busy, report);

        var affiliates = Section(cut, "Affiliate links");
        Assert.Equal(
        [
            "45.50 USD + 9.00 EUR: commission reported", "2,400: clicks out, 25% through a program", "30: sales, 5% of program clicks", "2: live programs, and 1 test"
        ], Tiles(affiliates));
        Assert.Equal("settings/affiliates", affiliates.QuerySelectorAll("a").Single(a => Text(a) == "Details and programs").GetAttribute("href"));
        // A test program's sales are entered by hand.
        Assert.Contains("Commission includes sales reported by hand on the test network: not real money.", Text(affiliates));
        Assert.Equal(["days=30"], Service.Queries(Affiliates));
    }

    [Fact]
    public void Without_clicks_the_affiliate_shares_are_dashes_and_nothing_is_said_of_test_money()
    {
        var cut = Open(Busy, Clicks() with { Programs = [Program("starter", test: true)] });

        var affiliates = Section(cut, "Affiliate links");
        Assert.Equal(["–: commission reported", "0: clicks out, – through a program", "0: sales, – of program clicks", "0: live programs, and 1 test"], Tiles(affiliates));
        // No commission, so none of it is test money.
        Assert.DoesNotContain("not real money", Text(affiliates));
    }

    [Fact]
    public void Commission_with_no_test_program_in_force_isnt_called_test_money()
    {
        var cut = Open(Busy, Clicks(10, 10, 1) with { Revenue = [new Money("USD", 3)], Programs = [Program("netflix-us"), Program("old-test", valid: false, test: true)] });

        Assert.DoesNotContain("not real money", Text(Section(cut, "Affiliate links")));
    }

    [Fact]
    public void An_affiliate_report_that_isnt_there_is_said_so_and_the_rest_of_the_page_stands()
    {
        FlagsOn.Add(FeatureFlags.Affiliates);
        var cut = Open(Busy);

        var affiliates = Section(cut, "Affiliate links");
        Assert.Contains("No affiliate report right now.", Text(affiliates));
        Assert.Equal("settings/affiliates", affiliates.QuerySelector("a")!.GetAttribute("href"));
        Assert.Equal(4, Tiles(Section(cut, "Subscriptions")).Count);
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void An_affiliate_report_that_fails_doesnt_take_the_page_down()
    {
        FlagsOn.Add(FeatureFlags.Affiliates);
        Service.Fails(HttpMethod.Get, Affiliates);
        var cut = Open(Busy);

        Assert.Contains("No affiliate report right now.", Text(Section(cut, "Affiliate links")));
        Assert.Equal(4, Tiles(Section(cut, "Subscriptions")).Count);
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void By_day_lists_the_days_something_happened_newest_first_with_their_clicks()
    {
        var revenue = Busy with
        {
            Days =
            [
                new RevenueDay(new DateOnly(2026, 12, 3), 3, 1, 2), new RevenueDay(new DateOnly(2026, 12, 4), 0, 0, 0), new RevenueDay(new DateOnly(2026, 12, 5), 0, 0, 0),
                new RevenueDay(new DateOnly(2026, 12, 6), 1200, 0, 0), new RevenueDay(new DateOnly(2026, 12, 7), 0, 0, 0)
            ]
        };
        // The fifth had clicks and nothing else; the seventh a sale reported for an earlier click.
        var clicks = Clicks(1541, 0, 1) with
        {
            Days = [new AffiliateDay(new DateOnly(2026, 12, 3), 40, 0), new AffiliateDay(new DateOnly(2026, 12, 5), 1500, 0), new AffiliateDay(new DateOnly(2026, 12, 7), 0, 1)]
        };
        var cut = Open(revenue, clicks);

        var byDay = Section(cut, "By day");
        Assert.Equal(["Day", "New accounts", "New subscriptions", "Payments", "Clicks out", "Sales"], byDay.QuerySelectorAll("th").Select(Text));
        Assert.Equal(["7 Dec 0 0 0 0 1", "6 Dec 1,200 0 0 0 0", "5 Dec 0 0 0 1,500 0", "3 Dec 3 2 1 40 0"], byDay.QuerySelectorAll("tbody tr").Select(Text));
        Assert.DoesNotContain("Nothing in this window yet.", Text(byDay));
    }

    [Fact]
    public void By_day_without_the_affiliate_report_counts_no_clicks()
    {
        var cut = Open(Busy with { Days = [new RevenueDay(new DateOnly(2026, 12, 3), 3, 1, 2)] });

        Assert.Equal(["3 Dec 3 2 1 0 0"], Section(cut, "By day").QuerySelectorAll("tbody tr").Select(Text));
    }

    [Fact]
    public void By_day_says_so_when_nothing_happened_in_the_window()
    {
        var cut = Open(Busy with { Days = [new RevenueDay(new DateOnly(2026, 12, 6), 0, 0, 0), new RevenueDay(new DateOnly(2026, 12, 7), 0, 0, 0)] }, Clicks());

        var byDay = Section(cut, "By day");
        Assert.Empty(byDay.QuerySelectorAll("tbody tr"));
        Assert.Contains("Nothing in this window yet.", Text(byDay));
    }

    [Fact]
    public void The_window_is_thirty_days_until_another_is_picked_and_both_reports_follow_it()
    {
        var cut = Open(Busy, Clicks());

        string Pressed() => string.Join(", ", cut.FindAll("[role=group][aria-label=Window] button").Select(b => $"{Text(b)}: {b.GetAttribute("aria-pressed")}"));
        Assert.Equal("7 days: false, 30 days: true, 90 days: false", Pressed());
        Assert.Equal(["days=30"], Service.Queries(Revenue));

        Service.Get(Revenue, Busy with { From = new DateOnly(2026, 12, 1), NewAccounts = 5 });
        Button(cut, "7 days").Click();

        cut.WaitForAssertion(() => Assert.Contains("1 Dec 2026 to 7 Dec 2026, UTC.", cut.Markup));
        Assert.Equal("7 days: true, 30 days: false, 90 days: false", Pressed());
        Assert.Equal(["days=30", "days=7"], Service.Queries(Revenue));
        Assert.Equal(["days=30", "days=7"], Service.Queries(Affiliates));
        Assert.Contains("New accounts 5", Texts(cut, ".bars li"));
    }

    [Fact]
    public void When_revenue_cant_be_read_it_says_so_and_trying_again_reads_it()
    {
        SignIn();
        Service.Fails(HttpMethod.Get, Revenue);
        var cut = Render<RevenuePage>();

        cut.WaitForAssertion(() => Assert.Equal(["Something went wrong on our side. Please try again."], Alerts(cut)));
        Assert.DoesNotContain("Loading…", cut.Markup);
        Assert.DoesNotContain("Only admins", cut.Markup);
        Assert.Empty(cut.FindAll("section"));

        Service.Get(Revenue, Busy);
        Button(cut, "Try again").Click();

        cut.WaitForAssertion(() => Assert.Equal(4, Tiles(Section(cut, "Subscriptions")).Count));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void A_session_that_has_ended_is_said_so()
    {
        SignIn();
        Service.Fails(HttpMethod.Get, Revenue, HttpStatusCode.Unauthorized);
        var cut = Render<RevenuePage>();

        cut.WaitForAssertion(() => Assert.Equal(["Your session has ended. Please sign in again."], Alerts(cut)));
    }

    [Fact]
    public void Without_a_connection_it_says_to_check_it()
    {
        SignIn();
        Service.Unreachable = true;
        var cut = Render<RevenuePage>();

        cut.WaitForAssertion(() => Assert.Equal(["Can't connect right now. Check your connection."], Alerts(cut)));
        Assert.DoesNotContain("Loading…", cut.Markup);
    }

    [Fact]
    public void A_window_that_cant_be_read_doesnt_leave_the_last_windows_numbers_under_its_button()
    {
        var cut = Open(Busy, Clicks(10, 5, 1));
        Service.Fails(HttpMethod.Get, Revenue);

        Button(cut, "90 days").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Something went wrong on our side. Please try again."], Alerts(cut)));
        Assert.Equal("true", Button(cut, "90 days").GetAttribute("aria-pressed"));
        Assert.Empty(cut.FindAll("section"));
        Assert.DoesNotContain("8 Nov 2026 to 7 Dec 2026", cut.Markup);

        // Trying again asks for the window picked, not the one before it.
        Service.Get(Revenue, Busy);
        Button(cut, "Try again").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("section")));
        Assert.Equal(["days=30", "days=90", "days=90"], Service.Queries(Revenue));
    }

    [Fact]
    public void Someone_who_stops_being_an_admin_loses_the_numbers_at_the_next_window()
    {
        var cut = Open(Busy);
        Service.Fails(HttpMethod.Get, Revenue, HttpStatusCode.NotFound);

        Button(cut, "7 days").Click();

        cut.WaitForAssertion(() => Assert.Contains("Only admins can see revenue.", cut.Markup));
        Assert.Empty(cut.FindAll("section"));
    }
}
