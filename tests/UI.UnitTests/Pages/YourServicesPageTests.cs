using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Your services: the streaming services a member pays for, what each costs them an hour watched, and which of
/// their shows are on a service they haven't picked.
/// </summary>
public class YourServicesPageTests : PageTests
{
    private const string Directory = "analytics/api/v1/networks/services", Mine = "analytics/api/v1/me/services", Report = "analytics/api/v1/me/services/report";

    private static readonly Guid Severance = Guid.NewGuid(), Andor = Guid.NewGuid();

    private static readonly ServiceDirectory Known = new("November 2026", "each service's own site",
        [new ServiceInfo("apple", "Apple TV", 9.99m, null, null, ["Apple TV+"]),
         new ServiceInfo("disney", "Disney+", 11.99m, null, null, ["Disney+"]),
         new ServiceInfo("pbs", "PBS", 0, null, null, ["PBS"]),
         new ServiceInfo("mubi", "Mubi", null, null, null, ["Mubi"])]);

    private static ServiceUse Use(string key, string name, decimal? usd, int minutes, decimal? perHour, string verdict, params ServiceShow[] watched) =>
        new(key, name, usd, minutes, perHour, verdict, watched, []);

    private IRenderedComponent<YourServicesPage> Open(MyServices mine, ServicesReport? report = null)
    {
        SignIn();
        Service.Get(Directory, Known);
        Service.Get(Mine, mine);
        if (report is not null)
        {
            Service.Get(Report, report);
        }
        var cut = Render<YourServicesPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    [Fact]
    public void A_free_member_is_pointed_to_the_plans_and_shown_no_services()
    {
        var cut = Open(new MyServices("free", false, []));

        Assert.Contains("See plans", cut.Find(".plan-note").TextContent);
        Assert.Empty(cut.FindAll(".service-pick"));
    }

    [Fact]
    public void Each_service_is_listed_with_its_price_and_the_members_own_are_ticked()
    {
        var cut = Open(new MyServices("plus", true, ["apple"]), new ServicesReport(30, 0, 0, 0, [], [], "November 2026"));

        Assert.Equal(["from $9.99 a month", "from $11.99 a month", "Free", "Price unknown"], cut.FindAll(".service-pick .muted").Select(p => p.TextContent));
        Assert.Equal([true, false, false, false], cut.FindAll(".service-pick input").Select(i => i.HasAttribute("checked")));
        Assert.Contains("Pick your services below", cut.Markup);
        Assert.True(cut.Find("button.btn").HasAttribute("disabled"));
    }

    [Fact]
    public void The_report_says_what_each_service_costs_an_hour_and_what_to_make_of_it()
    {
        var report = new ServicesReport(30, 21.98m, 1, 600,
            [Use("apple", "Apple TV", 9.99m, 600, 1.00m, "value", new ServiceShow(Severance, "Severance", 600, 12, null)),
             Use("disney", "Disney+", 11.99m, 0, null, "pause"),
             Use("mubi", "Mubi", null, 0, null, "unknown")],
            [new ServiceUse("max", "Max", 9.99m, 0, null, "missing", [], [new ServiceShow(Andor, "The Pitt", 0, 0, null)])], "November 2026");

        var cut = Open(new MyServices("plus", true, ["apple", "disney", "mubi"]), report);

        Assert.Equal(["Good value: $1.00 an hour", "Could pause: nothing watched, nothing coming", "No known price, so no cost per hour"],
            cut.FindAll(".service-use .strong").Select(v => v.TextContent));
        Assert.Equal(["tone-good", "tone-bad", "tone-info"], cut.FindAll(".service-use").Select(u => u.ClassList.Single(c => c.StartsWith("tone-", StringComparison.Ordinal))));
        Assert.Contains("$2.20", cut.Find(".service-total").TextContent);
        Assert.Contains("One of your services has no known price", cut.Markup);
        Assert.Contains("Severance", cut.Find(".service-use").TextContent);
        Assert.Contains("The Pitt", cut.Find(".plain-list").TextContent);
        Assert.Contains("from $9.99 a month", cut.Find(".plain-list").TextContent);
    }

    [Fact]
    public void Ticking_a_service_and_saving_sends_the_whole_choice()
    {
        var cut = Open(new MyServices("plus", true, ["apple"]), new ServicesReport(30, 9.99m, 0, 0, [], [], "November 2026"));

        cut.FindAll(".service-pick input")[1].Change(true);
        Assert.False(cut.Find("button.btn").HasAttribute("disabled"));
        Service.Get(Mine, new MyServices("plus", true, ["apple", "disney"]));
        cut.Find("button.btn").Click();

        cut.WaitForAssertion(() => Assert.True(cut.Find("button.btn").HasAttribute("disabled")));
        var sent = Assert.Single(Service.Sent(HttpMethod.Put, Mine));
        Assert.Contains("apple", sent);
        Assert.Contains("disney", sent);
    }

    [Fact]
    public void Unticking_back_to_what_was_saved_leaves_nothing_to_save()
    {
        var cut = Open(new MyServices("plus", true, ["apple"]), new ServicesReport(30, 9.99m, 0, 0, [], [], "November 2026"));

        cut.FindAll(".service-pick input")[1].Change(true);
        cut.FindAll(".service-pick input")[1].Change(false);

        Assert.True(cut.Find("button.btn").HasAttribute("disabled"));
    }

    [Fact]
    public void A_save_that_went_through_but_couldnt_be_read_back_says_so()
    {
        var cut = Open(new MyServices("plus", true, ["apple"]), new ServicesReport(30, 9.99m, 0, 0, [], [], "November 2026"));
        cut.FindAll(".service-pick input")[1].Change(true);

        Service.Fails(HttpMethod.Get, Mine);
        cut.Find("button.btn").Click();

        cut.WaitForElement("[role=alert]");
    }

    [Fact]
    public void A_visitor_is_asked_to_sign_in()
    {
        var cut = Render<YourServicesPage>();

        Assert.Contains("Sign in to see what your streaming services cost you.", cut.Markup);
    }
}
