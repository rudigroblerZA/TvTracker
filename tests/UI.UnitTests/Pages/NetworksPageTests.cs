using System.Net;
using System.Text.RegularExpressions;
using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Network report cards: how each network's shows rate, end and come back against the whole catalog, in the order
/// the member picks, with the price of the service behind each where the directory knows it.
/// </summary>
public partial class NetworksPageTests : PageTests
{
    private const string Path = "analytics/api/v1/insights/networks", Directory = "analytics/api/v1/networks/services", Mine = "analytics/api/v1/me/services";

    private static readonly Guid Severance = Guid.NewGuid(), Dickinson = Guid.NewGuid(), TedLasso = Guid.NewGuid();

    // Half the catalog's endings stick, six seasons in ten come back, and the typical wait is a year.
    private static readonly NetworkReport Catalog = new("", 900, 400, 7.0, new NetworkEndings(200, 100, 60, 30, 10), new NetworkRenewals(1000, 600), 365, 800, 0.2, [], []);

    private static NetworkReport Bare(string network, int shows = 5, int ended = 0) => new(network, shows, ended, null, null, null, null, 0, 0, [], []);

    private static NetworkReport Scored(string network, double rating, int sticks, int renewed, int? wait) =>
        Bare(network) with { AverageRating = rating, Endings = new NetworkEndings(10, sticks, 0, 0, 0), Renewals = new NetworkRenewals(10, renewed), MedianWaitDays = wait };

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private static string Text(AngleSharp.Dom.IElement element) => Spaces().Replace(element.TextContent, " ").Trim();

    private IRenderedComponent<NetworksPage> Open(NetworkReportCards? cards = null, bool signedIn = true)
    {
        if (signedIn)
        {
            SignIn();
        }
        if (cards is not null)
        {
            Service.Get(Path, cards);
        }
        var cut = Render<NetworksPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    private static List<string> Names(IRenderedComponent<NetworksPage> cut) => [.. cut.FindAll(".network-card h2").Select(h => h.TextContent)];

    // Each figure of a card as "what: how much", in the order shown.
    private static List<string> Figures(AngleSharp.Dom.IElement card) =>
        [.. card.QuerySelectorAll("dt").Zip(card.QuerySelectorAll("dd"), (what, howMuch) => $"{what.TextContent}: {howMuch.TextContent}")];

    [Fact]
    public void A_card_sets_each_of_a_networks_figures_against_the_catalogs()
    {
        var apple = new NetworkReport("Apple TV+", 12, 5, 7.94, new NetworkEndings(4, 3, 0, 0, 1), new NetworkRenewals(10, 8), 425, 6, 0.4,
            [new NetworkShow(Severance, "Severance", null, 8.7), new NetworkShow(TedLasso, "Ted Lasso", null, null)],
            [new NetworkShow(Dickinson, "Dickinson", null, 7.5)]);

        var card = Open(new NetworkReportCards(Catalog, [apple])).Find(".network-card");

        Assert.Contains("12 shows · 5 ended · rated 7.9 on average", card.TextContent);
        Assert.Equal(["Ends strongly: 75% of 4 endings · catalog 50%", "Fizzles out: 25%", "Seasons that come back: 80% · catalog 60%",
            "Typical wait between seasons: 14 months · catalog 12 months", "Drops whole seasons at once: 40%"], Figures(card));
        var lists = card.QuerySelectorAll("p.small").Select(Text).ToList();
        Assert.Contains("Best rated: Severance 8.7, Ted Lasso", lists);
        Assert.Contains("Great endings: Dickinson 7.5", lists);
        Assert.Equal([$"shows/{Severance}", $"shows/{TedLasso}", $"shows/{Dickinson}"], card.QuerySelectorAll("a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void A_card_leaves_out_what_isnt_known_of_its_network()
    {
        // One season in twenty dropped at once is too few to call a habit.
        var card = Open(new NetworkReportCards(Catalog, [Bare("Dropout", shows: 6, ended: 1) with { DropsAtOnce = 0.05 }])).Find(".network-card");

        Assert.Contains("6 shows · 1 ended", card.TextContent);
        Assert.DoesNotContain("rated", card.TextContent);
        Assert.Empty(Figures(card));
        Assert.DoesNotContain("Best rated", card.TextContent);
        Assert.DoesNotContain("Great endings", card.TextContent);
    }

    [Fact]
    public void Without_the_catalogs_figures_a_card_gives_its_own_alone()
    {
        var card = Open(new NetworkReportCards(null, [Scored("FX", 8.1, sticks: 7, renewed: 9, wait: 45)])).Find(".network-card");

        Assert.Equal(["Ends strongly: 70% of 10 endings", "Seasons that come back: 90%", "Typical wait between seasons: 45 days"], Figures(card));
    }

    [Fact]
    public void A_figure_clearly_better_or_worse_than_the_catalogs_is_marked_so()
    {
        // Against 50% of endings, 60% of renewals and a year's wait: clearly better, clearly worse, and too close to call.
        var cut = Open(new NetworkReportCards(Catalog,
            [Scored("Better", 8, sticks: 8, renewed: 9, wait: 200), Scored("Worse", 6, sticks: 2, renewed: 3, wait: 700), Scored("Alike", 7, sticks: 5, renewed: 6, wait: 370)]));

        var tones = cut.FindAll(".network-card").Select(card => card.QuerySelectorAll("dd").Select(d => d.ClassName ?? "").ToList()).ToList();
        Assert.Equal(["tone-good", "tone-good", "tone-good"], tones[0]);
        Assert.Equal(["tone-bad", "tone-bad", "tone-bad"], tones[1]);
        Assert.Equal(["", "", ""], tones[2]);
    }

    [Fact]
    public void The_cards_come_in_the_order_picked_with_networks_lacking_the_figure_last()
    {
        var cut = Open(new NetworkReportCards(Catalog,
            [Scored("Big", 7.0, sticks: 5, renewed: 9, wait: 300), Bare("Unknown"), Scored("Loved", 8.5, sticks: 9, renewed: 4, wait: 500), Scored("Quick", 6.0, sticks: 2, renewed: 6, wait: 100)]));

        // As the service sent them (by shows) until a sort is picked.
        Assert.Equal(["Big", "Unknown", "Loved", "Quick"], Names(cut));
        Assert.Equal("Most shows", cut.Find(".chips .active").TextContent);

        void Pick(string sort) => cut.FindAll(".chips button").Single(b => b.TextContent == sort).Click();

        Pick("Best endings");
        Assert.Equal(["Loved", "Big", "Quick", "Unknown"], Names(cut));
        Assert.Equal("Best endings", cut.Find(".chips .active").TextContent);
        Pick("Most renewals");
        Assert.Equal(["Big", "Quick", "Loved", "Unknown"], Names(cut));
        Pick("Shortest waits");
        Assert.Equal(["Quick", "Big", "Loved", "Unknown"], Names(cut));
        Pick("Best rated");
        Assert.Equal(["Loved", "Big", "Quick", "Unknown"], Names(cut));
        Pick("Most shows");
        Assert.Equal(["Big", "Unknown", "Loved", "Quick"], Names(cut));
        // Sorting is the page's own work: nothing is asked for again.
        Assert.Single(Service.Calls, c => c == $"GET {Path}");
    }

    [Fact]
    public void A_network_with_a_known_service_says_what_it_costs_and_whether_the_member_has_it()
    {
        Service.Get(Directory, new ServiceDirectory("November 2026", "https://prices.test/",
            [new ServiceInfo("paramount", "Paramount+", 8.99m, null, null, ["CBS", "Showtime"]),
             new ServiceInfo("netflix", "Netflix", 7.99m, null, null, ["Netflix"]),
             new ServiceInfo("pbs", "PBS", 0, null, null, ["PBS"]),
             new ServiceInfo("tubi", "Tubi", 0, "Free with ads", null, ["Tubi"]),
             new ServiceInfo("mubi", "Mubi", null, null, null, ["Mubi"])]));
        Service.Get(Mine, new MyServices("plus", true, ["netflix"]));

        var cut = Open(new NetworkReportCards(null, [Bare("CBS"), Bare("Showtime"), Bare("Netflix"), Bare("PBS"), Bare("Tubi"), Bare("Mubi"), Bare("Dropout")]));

        string? Price(string network) => cut.FindAll(".network-card").Single(c => c.QuerySelector("h2")!.TextContent == network).QuerySelector(".network-price")?.TextContent;
        Assert.Equal("On Paramount+ · from $8.99 a month · free over the air in the US", Price("CBS"));
        Assert.Equal("On Paramount+ · from $8.99 a month", Price("Showtime"));
        Assert.Equal("from $7.99 a month", Price("Netflix"));
        Assert.Equal("Free", Price("PBS"));
        Assert.Equal("Free with ads", Price("Tubi"));
        Assert.Equal("Price unknown", Price("Mubi"));
        Assert.Null(Price("Dropout"));
        Assert.Equal("Netflix", Assert.Single(cut.FindAll(".network-card"), c => c.TextContent.Contains("You have it", StringComparison.Ordinal)).QuerySelector("h2")!.TextContent);
        Assert.Contains("checked November 2026", cut.Markup);
        Assert.Equal("https://prices.test/", cut.FindAll("a").Single(a => a.TextContent == "source").GetAttribute("href"));
    }

    [Fact]
    public void The_cards_stand_without_the_services_and_their_prices()
    {
        Service.Fails(HttpMethod.Get, Directory);
        Service.Fails(HttpMethod.Get, Mine, HttpStatusCode.Forbidden);

        var cut = Open(new NetworkReportCards(Catalog, [Bare("CBS"), Bare("Netflix")]));

        Assert.Equal(["CBS", "Netflix"], Names(cut));
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Empty(cut.FindAll(".network-price"));
        Assert.DoesNotContain("Prices are estimates", cut.Markup);
        Assert.DoesNotContain("You have it", cut.Markup);
    }

    [Fact]
    public void No_report_cards_yet_says_when_there_will_be_some()
    {
        var cut = Open(new NetworkReportCards(null, []));

        Assert.Contains("Nothing yet: report cards are worked out hourly", cut.Markup);
        Assert.Empty(cut.FindAll(".chips"));
        Assert.Empty(cut.FindAll(".network-card"));
    }

    [Fact]
    public void Your_services_is_linked_while_its_flag_is_on()
    {
        FlagsOn.Add("your-services");

        var cut = Open(new NetworkReportCards(null, [Bare("CBS")]));

        Assert.Contains("Your services", cut.WaitForElement("a[href=services]").TextContent);
    }

    [Fact]
    public void Your_services_isnt_linked_while_its_flag_is_off()
    {
        var cut = Open(new NetworkReportCards(null, [Bare("CBS")]));

        Assert.Empty(cut.FindAll("a[href=services]"));
    }

    [Fact]
    public void A_visitor_is_asked_to_sign_in()
    {
        var cut = Open(new NetworkReportCards(Catalog, [Bare("CBS")]), signedIn: false);

        Assert.Contains("Sign in to compare networks and streamers.", cut.Markup);
        Assert.Empty(cut.FindAll(".network-card"));
    }

    [Fact]
    public void Report_cards_that_cant_be_read_say_so_and_can_be_asked_for_again()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        Assert.Contains("Something went wrong on our side", cut.WaitForElement("[role=alert]").TextContent);
        Assert.Empty(cut.FindAll(".network-card"));

        Service.Get(Path, new NetworkReportCards(null, [Bare("CBS")]));
        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Equal(["CBS"], Names(cut)));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void Report_cards_the_service_has_no_answer_for_say_so_and_stop_waiting()
    {
        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains("The report cards aren't available right now.", cut.Find("[role=alert]").TextContent));
        Assert.DoesNotContain("Loading…", cut.Markup);
    }

    [Fact]
    public void The_sort_picked_is_marked_as_pressed_for_a_screen_reader()
    {
        var cut = Open(new NetworkReportCards(Catalog, [Scored("Big", 7.0, sticks: 5, renewed: 9, wait: 300)]));

        cut.FindAll(".chips button").Single(b => b.TextContent == "Best endings").Click();

        Assert.Equal("Best endings", cut.Find(".chips [aria-pressed=true]").TextContent);
        Assert.Equal(cut.FindAll(".chips button").Count - 1, cut.FindAll(".chips [aria-pressed=false]").Count);
    }
}
