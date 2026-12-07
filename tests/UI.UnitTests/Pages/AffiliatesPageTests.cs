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
/// Affiliate links, for admins: where-to-watch clicks and the sales networks report back, by day, service, link,
/// plan and show over a window of days, and under them the programs an admin sets up (<c>AffiliateProgramsEditor</c>).
/// </summary>
public class AffiliatesPageTests : PageTests
{
    private const string Report = "financials/api/v1/affiliates/report", Programs = "financials/api/v1/affiliates/programs";

    private const string PostbackUrl = "https://m.tv.example/financials/api/v1/affiliates/postback/{name}";

    private static readonly DateOnly From = new(2026, 11, 8), To = new(2026, 12, 7);

    private static readonly Guid Severance = Guid.NewGuid(), TheBear = Guid.NewGuid();

    private static readonly AffiliateReport Quiet = new(From, To, 0, 0, 0, [], [], [], [], [], [], []);

    private static readonly AffiliateReport Busy = Quiet with { Clicks = 2400, AffiliatedClicks = 600, Conversions = 30, Revenue = [new Money("USD", 45.5m)] };

    private static readonly AffiliateProgramSettings NetflixUs =
        new("netflix-us", ["Netflix", "Hulu"], ["US", "GB"], "https://network.example/c/1?u={url}&s={click}", true, "USD", Test: false, Enabled: true, Usable: true);

    private static readonly AffiliateProgramSettings Starter = new("max-test", ["Max"], [], "", false, "EUR", Test: true, Enabled: true, Usable: true);

    private static AffiliateServiceRow Uncovered(string service, int clicks) => new(service, null, clicks, 0, 0, null, null, null);

    private static AffiliatePrograms Set(bool testNetwork, params AffiliateProgramSettings[] programs) => new(programs, [], testNetwork, PostbackUrl);

    private static string Text(IElement element) => string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static List<string> Texts(IRenderedComponent<AffiliatesPage> cut, string selector) => [.. cut.FindAll(selector).Select(Text)];

    private static IElement Button(IRenderedComponent<AffiliatesPage> cut, string text) => cut.FindAll("button").Single(b => Text(b) == text);

    private static List<string> Alerts(IRenderedComponent<AffiliatesPage> cut) => Texts(cut, "[role=alert] span");

    /// <summary>
    /// A section of the page by its heading.
    /// </summary>
    private static IElement Section(IRenderedComponent<AffiliatesPage> cut, string heading) => cut.FindAll("section").Single(s => Text(s.QuerySelector("h2")!) == heading);

    /// <summary>
    /// A table's rows, each as its cells' texts.
    /// </summary>
    private static List<string> Rows(IElement table) => [.. table.QuerySelectorAll("tbody tr").Select(row => string.Join(" | ", row.QuerySelectorAll("td").Select(Text)))];

    private static IElement Form(IRenderedComponent<AffiliatesPage> cut) => cut.Find("form[aria-label='Affiliate program']");

    /// <summary>
    /// A field of the program's form by the words that start its label.
    /// </summary>
    private static IElement Field(IRenderedComponent<AffiliatesPage> cut, string label) =>
        Form(cut).QuerySelectorAll("label").Single(l => Text(l).StartsWith(label, StringComparison.Ordinal)).QuerySelector("input")!;

    private static SaveAffiliateProgram Sent(string body) => JsonSerializer.Deserialize<SaveAffiliateProgram>(body, ApiClientBase.JsonOptions)!;

    private int Reads(string path) => Service.Calls.Count(c => c == $"GET {path}");

    /// <summary>
    /// The page as an admin finds it once the service has answered, whatever it answered.
    /// </summary>
    private IRenderedComponent<AffiliatesPage> Open(AffiliateReport? report = null, AffiliatePrograms? programs = null)
    {
        SignIn();
        if (report is not null)
        {
            Service.Get(Report, report);
        }
        if (programs is not null)
        {
            Service.Get(Programs, programs);
        }
        var cut = Render<AffiliatesPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        if (programs is not null)
        {
            cut.WaitForAssertion(() => Assert.NotEmpty(Section(cut, "Programs").QuerySelectorAll(".actions")));
        }
        return cut;
    }

    [Fact]
    public void Signed_out_it_asks_for_an_admin_to_sign_in()
    {
        var cut = Render<AffiliatesPage>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in as an admin to see affiliate links.", cut.Markup));
        Assert.Empty(cut.FindAll("section"));
        Assert.Equal("settings", cut.Find("a").GetAttribute("href"));
    }

    [Fact]
    public void Someone_who_isnt_an_admin_is_told_so_and_isnt_shown_the_programs()
    {
        // The service answers anyone else as if there were nothing there.
        var cut = Open();

        Assert.Contains("Only admins can see affiliate links.", cut.Markup);
        Assert.Empty(cut.FindAll("section"));
        Assert.Empty(Alerts(cut));
        Assert.DoesNotContain($"GET {Programs}", Service.Calls);
    }

    [Fact]
    public void The_tiles_give_clicks_how_many_went_through_a_program_sales_and_commission()
    {
        var cut = Open(Busy with { Revenue = [new Money("USD", 45.5m), new Money("EUR", 9)] });

        Assert.Contains("8 Nov 2026 to 7 Dec 2026, UTC.", cut.Markup);
        Assert.Equal(["2,400: clicks out", "25%: through a program (600)", "30: sales reported, 5% of program clicks", "45.50 USD + 9.00 EUR: commission"],
            cut.FindAll(".stat").Select(t => $"{Text(t.QuerySelector(".stat-value")!)}: {Text(t.QuerySelector(".muted")!)}"));
    }

    [Fact]
    public void A_window_without_clicks_says_so_and_still_has_the_programs()
    {
        var cut = Open(Quiet, Set(testNetwork: false));

        Assert.Contains("No where-to-watch clicks in this window yet.", cut.Markup);
        Assert.Equal(["0: clicks out", "–: through a program (0)", "0: sales reported, – of program clicks", "–: commission"],
            cut.FindAll(".stat").Select(t => $"{Text(t.QuerySelector(".stat-value")!)}: {Text(t.QuerySelector(".muted")!)}"));
        Assert.Equal(["Programs"], Texts(cut, "h2"));
    }

    [Fact]
    public void Clicks_without_a_program_have_no_share_of_program_clicks_sold()
    {
        var cut = Open(Busy with { AffiliatedClicks = 0, Conversions = 0 });

        Assert.Equal(["0%", "through a program (0)", "sales reported, – of program clicks"],
            [Text(cut.FindAll(".stat-value")[1]), Text(cut.FindAll(".stat > .muted")[1]), Text(cut.FindAll(".stat > .muted")[2])]);
    }

    [Fact]
    public void By_day_has_the_days_with_clicks_or_sales_and_says_what_sold()
    {
        var cut = Open(Busy with
        {
            Days =
            [
                new AffiliateDay(new DateOnly(2026, 12, 4), 200, 0), new AffiliateDay(new DateOnly(2026, 12, 5), 0, 0), new AffiliateDay(new DateOnly(2026, 12, 6), 50, 2),
                new AffiliateDay(new DateOnly(2026, 12, 7), 0, 1)
            ]
        });

        var days = Section(cut, "By day").QuerySelectorAll("li");
        Assert.Equal(["Fri 4 Dec 200", "Sun 6 Dec 50 · 2 sold", "Mon 7 Dec 0 · 1 sold"], days.Select(Text));
        // Against the busiest day; a day with a sale and no click has no bar.
        Assert.Equal(["100%", "25%", "0%"], days.Select(d => d.QuerySelector(".bar")!.GetAttribute("style")!.Replace("width:", "", StringComparison.Ordinal).Trim()));
    }

    [Fact]
    public void By_service_gives_each_services_program_and_what_it_earned_and_dashes_where_there_is_no_program()
    {
        var cut = Open(Busy with
        {
            Services =
            [
                new AffiliateServiceRow("Netflix", "netflix-us", 1200, 24, 36.6m, "USD", 0.0305m, 0.02), new AffiliateServiceRow("Max", "max-test", 10, 0, 0, "EUR", null, null),
                Uncovered("Hulu", 1100)
            ]
        });

        var services = Section(cut, "By service");
        Assert.Equal(["Service", "Program", "Clicks", "Sales", "Rate", "Commission", "Per click"], services.QuerySelectorAll("th").Select(Text));
        Assert.Equal([$"Netflix | netflix-us | 1,200 | 24 | {0.02:P1} | 36.60 USD | 0.031 USD", "Max | max-test | 10 | 0 | – | 0.00 EUR | –", "Hulu | none | 1,100 | – | – | – | –"],
            Rows(services));
    }

    [Fact]
    public void Services_sending_clicks_without_a_program_are_named_as_worth_one_the_busiest_five_first()
    {
        var cut = Open(Busy with
        {
            Services =
            [
                Uncovered("Hulu", 1100), Uncovered("Tubi", 0), Uncovered("Max", 30), new AffiliateServiceRow("Netflix", "netflix-us", 5000, 1, 3, "USD", null, null),
                Uncovered("Peacock", 2000), Uncovered("Mubi", 5), Uncovered("Britbox", 40), Uncovered("Crunchyroll", 2)
            ]
        });

        Assert.Contains("Worth a program: Peacock (2,000 clicks), Hulu (1,100 clicks), Britbox (40 clicks), Max (30 clicks), Mubi (5 clicks) sent people on without one.",
            Text(Section(cut, "By service")));
    }

    [Fact]
    public void Nothing_is_said_to_be_worth_a_program_when_every_service_with_clicks_has_one()
    {
        var cut = Open(Busy with { Services = [new AffiliateServiceRow("Netflix", "netflix-us", 1200, 24, 36.6m, "USD", null, null), Uncovered("Tubi", 0)] });

        Assert.DoesNotContain("Worth a program", Text(Section(cut, "By service")));
    }

    [Fact(Skip = "BUG: a service that sent one click without a program is said to have sent \"1 clicks\".")]
    public void A_service_that_sent_one_click_without_a_program_is_said_in_the_singular()
    {
        var cut = Open(Busy with { Services = [Uncovered("Mubi", 1)] });

        Assert.Contains("Worth a program: Mubi (1 click) sent people on without one.", Text(Section(cut, "By service")));
    }

    [Fact]
    public void Where_the_clicks_come_from_names_each_link_and_each_viewers_plan()
    {
        var cut = Open(Busy with
        {
            Surfaces = [new AffiliateBreakdown("watch-now", 1500, 20), new AffiliateBreakdown("where-to-watch", 800, 10), new AffiliateBreakdown("episode-page", 100, 0)],
            Plans = [new AffiliateBreakdown("signed-out", 1000, 5), new AffiliateBreakdown("unknown", 4, 0), new AffiliateBreakdown("free", 1300, 20)]
        });

        var tables = Section(cut, "Where the clicks come from").QuerySelectorAll("table");
        Assert.Equal(["Link", "Clicks", "Sales"], tables[0].QuerySelectorAll("th").Select(Text));
        // A link this page has no name for goes by its key.
        Assert.Equal(["Show page: Watch on … | 1,500 | 20", "Show page: Where to watch | 800 | 10", "episode-page | 100 | 0"], Rows(tables[0]));
        Assert.Equal(["Viewer's plan", "Clicks", "Sales"], tables[1].QuerySelectorAll("th").Select(Text));
        Assert.Equal(["Signed out | 1,000 | 5", "Signed in (plans off) | 4 | 0", "Free | 1,300 | 20"], Rows(tables[1]));
    }

    [Fact(Skip = "BUG: the paid plan is listed under its key, \"Plus\", not the name it has everywhere else, \"Pro\".")]
    public void A_viewers_plan_goes_by_the_name_it_has_everywhere_else()
    {
        var cut = Open(Busy with { Plans = [new AffiliateBreakdown("plus", 90, 5), new AffiliateBreakdown("family", 10, 0)] });

        Assert.Equal(["Pro | 90 | 5", "Family | 10 | 0"], Rows(Section(cut, "Where the clicks come from").QuerySelectorAll("table")[1]));
    }

    [Fact]
    public void The_shows_sending_the_most_link_to_their_pages_and_say_what_sold()
    {
        var cut = Open(Busy with { Shows = [new AffiliateShowRow(Severance, "Severance", 1200, 3), new AffiliateShowRow(TheBear, "The Bear", 40, 0)] });

        var shows = Section(cut, "Shows sending the most");
        Assert.Equal(["Severance · 1,200 clicks, 3 sold", "The Bear · 40 clicks"], shows.QuerySelectorAll("li").Select(Text));
        Assert.Equal([$"shows/{Severance}", $"shows/{TheBear}"], shows.QuerySelectorAll("a").Select(a => a.GetAttribute("href")));
    }

    [Fact(Skip = "BUG: a show that sent one click is said to have sent \"1 clicks\".")]
    public void A_show_that_sent_one_click_is_said_in_the_singular()
    {
        var cut = Open(Busy with { Shows = [new AffiliateShowRow(Severance, "Severance", 1, 0)] });

        Assert.Equal(["Severance · 1 click"], Section(cut, "Shows sending the most").QuerySelectorAll("li").Select(Text));
    }

    [Fact]
    public void The_window_is_thirty_days_until_another_is_picked()
    {
        var cut = Open(Busy);

        string Pressed() => string.Join(", ", cut.FindAll("[role=group][aria-label=Window] button").Select(b => $"{Text(b)}: {b.GetAttribute("aria-pressed")}"));
        Assert.Equal("7 days: false, 30 days: true, 90 days: false", Pressed());
        Assert.Equal(["days=30"], Service.Queries(Report));

        Service.Get(Report, Busy with { From = new DateOnly(2026, 9, 9), Clicks = 9000 });
        Button(cut, "90 days").Click();

        cut.WaitForAssertion(() => Assert.Contains("9 Sep 2026 to 7 Dec 2026, UTC.", cut.Markup));
        Assert.Equal("7 days: false, 30 days: false, 90 days: true", Pressed());
        Assert.Equal(["days=30", "days=90"], Service.Queries(Report));
        Assert.Equal("9,000", Text(cut.Find(".stat-value")));
    }

    [Fact]
    public void When_the_report_cant_be_read_it_says_so_and_trying_again_reads_it()
    {
        SignIn();
        Service.Fails(HttpMethod.Get, Report);
        var cut = Render<AffiliatesPage>();

        cut.WaitForAssertion(() => Assert.Equal(["Something went wrong on our side. Please try again."], Alerts(cut)));
        Assert.DoesNotContain("Loading…", cut.Markup);
        Assert.DoesNotContain("Only admins", cut.Markup);
        Assert.Empty(cut.FindAll("section"));

        Service.Get(Report, Busy);
        Button(cut, "Try again").Click();

        cut.WaitForAssertion(() => Assert.Equal("2,400", Text(cut.Find(".stat-value"))));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void Without_a_connection_it_says_to_check_it()
    {
        SignIn();
        Service.Unreachable = true;
        var cut = Render<AffiliatesPage>();

        cut.WaitForAssertion(() => Assert.Equal(["Can't connect right now. Check your connection."], Alerts(cut)));
        Assert.DoesNotContain("Loading…", cut.Markup);
    }

    [Fact(Skip = "BUG: a window that can't be read leaves the last window's numbers under the new window's button.")]
    public void A_window_that_cant_be_read_doesnt_leave_the_last_windows_numbers_under_its_button()
    {
        var cut = Open(Busy);
        Service.Fails(HttpMethod.Get, Report);

        Button(cut, "7 days").Click();

        cut.WaitForAssertion(() => Assert.Single(Alerts(cut)));
        Assert.Equal("true", Button(cut, "7 days").GetAttribute("aria-pressed"));
        // Thirty days' numbers aren't seven days'.
        Assert.DoesNotContain("8 Nov 2026 to 7 Dec 2026", cut.Markup);
        Assert.Empty(cut.FindAll(".stat"));
    }

    [Fact]
    public void With_no_programs_it_says_what_a_click_does_meanwhile()
    {
        var cut = Open(Quiet, Set(testNetwork: false));

        var programs = Section(cut, "Programs");
        Assert.Contains("None yet: every click goes to the service's own link and is still counted", Text(programs));
        Assert.Empty(programs.QuerySelectorAll("table"));
        Assert.Equal(["Add a program"], programs.QuerySelectorAll("button").Select(Text));
        Assert.DoesNotContain("Also in force", Text(programs));
    }

    [Fact]
    public void Each_program_is_listed_with_what_it_covers_and_whether_it_is_in_use()
    {
        var cut = Open(Quiet, Set(true, NetflixUs, Starter, NetflixUs with { Name = "hulu-off", Enabled = false, Usable = false }, NetflixUs with { Name = "hulu-broken", Usable = false }));

        var programs = Section(cut, "Programs");
        Assert.Equal(["Program", "Services", "Regions", "Paid in", "Kind", ""], programs.QuerySelectorAll("th").Select(Text));
        Assert.Equal(
        [
            "netflix-us | Netflix, Hulu | US, GB | USD | Live | Edit Remove", "max-test | Max | Every region | EUR | Test | Edit Remove",
            "hulu-off | Netflix, Hulu | US, GB | USD | Live Off | Edit Remove", "hulu-broken | Netflix, Hulu | US, GB | USD | Live Not used | Edit Remove"
        ], Rows(programs));
        Assert.DoesNotContain("None yet", Text(programs));
        Assert.DoesNotContain("The test network isn't running here", Text(programs));
    }

    [Fact]
    public void Test_programs_without_the_test_network_are_said_not_to_be_used()
    {
        var cut = Open(Quiet, Set(false, Starter));

        var programs = Section(cut, "Programs");
        Assert.Contains("The test network isn't running here, so test programs aren't used: their services get plain links, still counted.", Text(programs));
        // And none can be added in bulk.
        Assert.Equal(["Edit", "Remove", "Add a program"], programs.QuerySelectorAll("button").Select(Text));
    }

    [Fact]
    public void Programs_in_force_from_configuration_are_named_under_the_list()
    {
        var cut = Open(Quiet, Set(true) with
        {
            Others =
            [
                new AffiliateProgramInfo("built-in", ["*"], [], "USD", true, "test-network", true), new AffiliateProgramInfo("prime", ["Prime Video", "Freevee"], [], "USD", true)
            ]
        });

        var programs = Section(cut, "Programs");
        Assert.Contains("Also in force, from configuration: built-in (the test network, for every service no program covers); prime (Prime Video, Freevee).", Text(programs));
        Assert.DoesNotContain("None yet", Text(programs));
    }

    [Fact]
    public void When_the_programs_cant_be_read_it_says_so_under_their_heading_and_trying_again_reads_them()
    {
        Service.Fails(HttpMethod.Get, Programs);
        var cut = Open(Busy);

        cut.WaitForAssertion(() => Assert.Equal(["Something went wrong on our side. Please try again."], Alerts(cut)));
        Assert.NotEmpty(Section(cut, "Programs").QuerySelectorAll("[role=alert]"));
        // The report stands.
        Assert.Equal("2,400", Text(cut.Find(".stat-value")));

        Service.Get(Programs, Set(false, NetflixUs));
        Section(cut, "Programs").QuerySelectorAll("button").Single(b => Text(b) == "Try again").Click();

        cut.WaitForAssertion(() => Assert.Single(Rows(Section(cut, "Programs"))));
        Assert.Empty(Alerts(cut));
        Assert.Equal(1, Reads(Report));
    }

    [Fact]
    public void A_new_program_is_a_live_one_asking_for_the_networks_link_where_there_is_no_test_network()
    {
        var cut = Open(Quiet, Set(testNetwork: false));

        Button(cut, "Add a program").Click();

        Assert.Equal("New program", Text(Form(cut).QuerySelector("h3")!));
        Assert.DoesNotContain(cut.FindAll("button"), b => Text(b) == "Add a program");
        Assert.False(Field(cut, "Name").HasAttribute("disabled"));
        Assert.Equal("USD", Field(cut, "Currency").GetAttribute("value"));
        // No test network to stand in: the box can't be ticked.
        Assert.False(Field(cut, "Test program").HasAttribute("checked"));
        Assert.True(Field(cut, "Test program").HasAttribute("disabled"));
        Assert.True(Field(cut, "Switched on").HasAttribute("checked"));
        Assert.Equal("A long random secret", Field(cut, "Postback key").GetAttribute("placeholder"));
        Assert.Contains($"It reports sales to {PostbackUrl} on the mobile gateway's public address.", Text(Form(cut)));

        Field(cut, "Name").Change(" netflix-us ");

        Assert.Contains("It reports sales to https://m.tv.example/financials/api/v1/affiliates/postback/netflix-us on", Text(Form(cut)));
    }

    [Fact]
    public void A_new_program_is_a_test_one_with_no_link_to_give_where_the_test_network_runs()
    {
        var cut = Open(Quiet, Set(testNetwork: true));

        Button(cut, "Add a program").Click();

        Assert.True(Field(cut, "Test program").HasAttribute("checked"));
        Assert.False(Field(cut, "Test program").HasAttribute("disabled"));
        Assert.DoesNotContain(Form(cut).QuerySelectorAll("label"), l => Text(l).StartsWith("The network's link", StringComparison.Ordinal));
        Assert.DoesNotContain(Form(cut).QuerySelectorAll("label"), l => Text(l).StartsWith("Postback key", StringComparison.Ordinal));

        Field(cut, "Test program").Change(false);

        Assert.Equal("https://network.example/c/123?u={url}&subId1={click}", Field(cut, "The network's link").GetAttribute("placeholder"));
        Assert.Equal("password", Field(cut, "Postback key").GetAttribute("type"));
    }

    [Fact]
    public void Saving_a_new_program_sends_it_under_its_name_and_reads_the_list_and_the_report_again()
    {
        var cut = Open(Quiet, Set(testNetwork: false));
        Service.On(HttpMethod.Put, $"{Programs}/netflix-us", _ => Service.Json("netflix-us"));

        Button(cut, "Add a program").Click();
        Field(cut, "Name").Change(" Netflix-US ");
        Field(cut, "Services").Change("Netflix, Hulu ,,");
        Field(cut, "Regions").Change("US,GB");
        Field(cut, "The network's link").Change(NetflixUs.Template);
        Field(cut, "Postback key").Change("a-long-random-secret");
        Service.Get(Programs, Set(false, NetflixUs));
        Form(cut).Submit();

        cut.WaitForAssertion(() => Assert.Equal("Saved netflix-us.", Text(Section(cut, "Programs").QuerySelector("[role=status]")!)));
        var sent = Sent(Assert.Single(Service.Sent(HttpMethod.Put, $"{Programs}/netflix-us")));
        Assert.Equal(["Netflix", "Hulu"], sent.Services);
        Assert.Equal(["US", "GB"], sent.Regions);
        Assert.Equal((NetflixUs.Template, "a-long-random-secret", "USD", false, true, true), (sent.Template, sent.PostbackKey, sent.Currency, sent.Test, sent.Enabled, sent.New));
        // The form closes, and the list and the report above are as they now are.
        Assert.Empty(cut.FindAll("form"));
        Assert.StartsWith("netflix-us | Netflix, Hulu | US, GB", Assert.Single(Rows(Section(cut, "Programs"))));
        Assert.Equal(2, Reads(Programs));
        Assert.Equal(2, Reads(Report));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void Editing_a_program_fills_the_form_with_it_keeps_its_name_and_saves_it_as_one_already_there()
    {
        var cut = Open(Quiet, Set(false, NetflixUs));
        Service.On(HttpMethod.Put, $"{Programs}/netflix-us", _ => Service.Json("netflix-us"));

        Button(cut, "Edit").Click();

        Assert.Equal("Edit netflix-us", Text(Form(cut).QuerySelector("h3")!));
        Assert.True(Field(cut, "Name").HasAttribute("disabled"));
        Assert.Equal("Netflix, Hulu", Field(cut, "Services").GetAttribute("value"));
        Assert.Equal("US, GB", Field(cut, "Regions").GetAttribute("value"));
        Assert.Equal(NetflixUs.Template, Field(cut, "The network's link").GetAttribute("value"));
        // Its key never comes back.
        Assert.Equal("", Field(cut, "Postback key").GetAttribute("value"));
        Assert.Equal("Leave empty to keep the one it has", Field(cut, "Postback key").GetAttribute("placeholder"));

        Field(cut, "Regions").Change("");
        Field(cut, "Switched on").Change(false);
        Form(cut).Submit();

        cut.WaitForAssertion(() => Assert.Equal("Saved netflix-us.", Text(Section(cut, "Programs").QuerySelector("[role=status]")!)));
        var sent = Sent(Assert.Single(Service.Sent(HttpMethod.Put, $"{Programs}/netflix-us")));
        Assert.Equal(["Netflix", "Hulu"], sent.Services);
        Assert.Empty(sent.Regions);
        // An empty key keeps the one it has.
        Assert.Equal((NetflixUs.Template, null, "USD", false, false, false), (sent.Template, sent.PostbackKey, sent.Currency, sent.Test, sent.Enabled, sent.New));
    }

    [Fact]
    public void Cancelling_closes_the_form_and_sends_nothing()
    {
        var cut = Open(Quiet, Set(false, NetflixUs));

        Button(cut, "Edit").Click();
        Field(cut, "Services").Change("Hulu");
        Button(cut, "Cancel").Click();

        Assert.Empty(cut.FindAll("form"));
        Assert.DoesNotContain(Service.Calls, c => !c.StartsWith("GET ", StringComparison.Ordinal));

        // And adding after an edit is a new program, not the one edited.
        Button(cut, "Add a program").Click();
        Assert.Equal("New program", Text(Form(cut).QuerySelector("h3")!));
        Assert.False(Field(cut, "Name").HasAttribute("disabled"));
        Assert.Equal("", Field(cut, "Services").GetAttribute("value"));
    }

    [Fact]
    public void A_program_the_service_refuses_shows_its_reason_and_keeps_the_form_as_typed()
    {
        var cut = Open(Quiet, Set(testNetwork: false));
        Service.On(HttpMethod.Put, $"{Programs}/netflix-us",
            _ => StandInHttp.Json("""{"errors":{"program":["The network's link is an https address with {url} in it."]}}""", HttpStatusCode.BadRequest));

        Button(cut, "Add a program").Click();
        Field(cut, "Name").Change("netflix-us");
        Field(cut, "Services").Change("Netflix");
        Field(cut, "The network's link").Change("http://nope");
        Form(cut).Submit();

        cut.WaitForAssertion(() => Assert.Equal(["The network's link is an https address with {url} in it."], Alerts(cut)));
        Assert.Equal("http://nope", Field(cut, "The network's link").GetAttribute("value"));
        Assert.Empty(Section(cut, "Programs").QuerySelectorAll("[role=status]"));
        Assert.False(Form(cut).QuerySelector("button[type=submit]")!.HasAttribute("disabled"));

        // Put right, it goes through.
        Service.On(HttpMethod.Put, $"{Programs}/netflix-us", _ => Service.Json("netflix-us"));
        Field(cut, "The network's link").Change(NetflixUs.Template);
        Form(cut).Submit();

        cut.WaitForAssertion(() => Assert.Equal("Saved netflix-us.", Text(Section(cut, "Programs").QuerySelector("[role=status]")!)));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void A_save_the_service_doesnt_take_says_why_it_might_not_and_keeps_the_form()
    {
        var cut = Open(Quiet, Set(testNetwork: false));
        Service.Fails(HttpMethod.Put, $"{Programs}/netflix-us", HttpStatusCode.NotFound);

        Button(cut, "Add a program").Click();
        Field(cut, "Name").Change("netflix-us");
        Form(cut).Submit();

        cut.WaitForAssertion(() =>
            Assert.Equal(["That didn't go through: affiliate links are switched off, or you're no longer signed in as an admin."], Alerts(cut)));
        Assert.Equal("netflix-us", Field(cut, "Name").GetAttribute("value"));
        Assert.Empty(Section(cut, "Programs").QuerySelectorAll("[role=status]"));
    }

    [Fact(Skip = "BUG: a program saved without a name is sent anyway, to the address of the whole list.")]
    public void A_program_without_a_name_isnt_sent()
    {
        var cut = Open(Quiet, Set(testNetwork: false));

        Button(cut, "Add a program").Click();
        Field(cut, "Services").Change("Netflix");
        Form(cut).Submit();

        cut.WaitForAssertion(() => Assert.False(Form(cut).QuerySelector("button[type=submit]")!.HasAttribute("disabled")));
        Assert.DoesNotContain(Service.Calls, c => c.StartsWith("PUT ", StringComparison.Ordinal));
        Assert.NotEmpty(cut.FindAll("form"));
    }

    [Fact]
    public void Removing_a_program_deletes_it_and_says_what_becomes_of_its_sales()
    {
        var cut = Open(Quiet, Set(false, NetflixUs, Starter));
        Service.On(HttpMethod.Delete, $"{Programs}/max-test", _ => Service.Json("max-test"));
        Service.Get(Programs, Set(false, NetflixUs));

        Section(cut, "Programs").QuerySelectorAll("tbody tr")[1].QuerySelectorAll("button").Single(b => Text(b) == "Remove").Click();

        cut.WaitForAssertion(() => Assert.StartsWith("Removed max-test. What's counted for it stays in the report", Text(Section(cut, "Programs").QuerySelector("[role=status]")!)));
        Assert.Single(Service.Calls, c => c == $"DELETE {Programs}/max-test");
        Assert.StartsWith("netflix-us", Assert.Single(Rows(Section(cut, "Programs"))));
        Assert.Equal(2, Reads(Report));
    }

    [Fact]
    public void A_removal_the_service_doesnt_take_says_so_and_the_program_stays()
    {
        var cut = Open(Quiet, Set(false, NetflixUs));
        Service.Fails(HttpMethod.Delete, $"{Programs}/netflix-us", HttpStatusCode.NotFound);

        Button(cut, "Remove").Click();

        cut.WaitForAssertion(() =>
            Assert.Equal(["That didn't go through: affiliate links are switched off, or you're no longer signed in as an admin."], Alerts(cut)));
        Assert.Single(Rows(Section(cut, "Programs")));
        Assert.False(Button(cut, "Remove").HasAttribute("disabled"));
    }

    [Fact]
    public void A_removal_that_fails_says_so_and_the_program_stays()
    {
        var cut = Open(Quiet, Set(false, NetflixUs));
        Service.Fails(HttpMethod.Delete, $"{Programs}/netflix-us");

        Button(cut, "Remove").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Something went wrong on our side. Please try again."], Alerts(cut)));
        Assert.Single(Rows(Section(cut, "Programs")));
        Assert.False(Button(cut, "Remove").HasAttribute("disabled"));
    }

    [Theory]
    [InlineData(0, "The main services all have a program already.")]
    [InlineData(1, "Added 1 test program.")]
    [InlineData(6, "Added 6 test programs.")]
    public void Adding_test_programs_for_the_main_services_says_how_many_were_added(int added, string said)
    {
        var cut = Open(Quiet, Set(testNetwork: true));
        Service.On(HttpMethod.Post, $"{Programs}/starters", _ => Service.Json(added));
        Service.Get(Programs, Set(true, Starter));

        Button(cut, "Add test programs for the main services").Click();

        cut.WaitForAssertion(() => Assert.Equal(said, Text(Section(cut, "Programs").QuerySelector("[role=status]")!)));
        Assert.Single(Service.Calls, c => c == $"POST {Programs}/starters");
        Assert.Single(Rows(Section(cut, "Programs")));
        Assert.Equal(2, Reads(Report));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void Test_programs_the_service_wont_add_are_said_so()
    {
        var cut = Open(Quiet, Set(testNetwork: true));
        Service.Fails(HttpMethod.Post, $"{Programs}/starters", HttpStatusCode.NotFound);

        Button(cut, "Add test programs for the main services").Click();

        cut.WaitForAssertion(() =>
            Assert.Equal(["That didn't go through: affiliate links are switched off, or you're no longer signed in as an admin."], Alerts(cut)));
        Assert.Empty(Section(cut, "Programs").QuerySelectorAll("[role=status]"));
    }

    [Fact]
    public void Adding_test_programs_leaves_a_form_being_filled_in_open()
    {
        var cut = Open(Quiet, Set(testNetwork: true));
        Service.On(HttpMethod.Post, $"{Programs}/starters", _ => Service.Json(2));

        Button(cut, "Add a program").Click();
        Field(cut, "Name").Change("hulu-us");
        Button(cut, "Add test programs for the main services").Click();

        cut.WaitForAssertion(() => Assert.Equal("Added 2 test programs.", Text(Section(cut, "Programs").QuerySelector("[role=status]")!)));
        Assert.Equal("hulu-us", Field(cut, "Name").GetAttribute("value"));
    }
}
