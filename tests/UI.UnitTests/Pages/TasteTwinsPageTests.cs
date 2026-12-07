using AngleSharp.Dom;
using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Taste twins: how many members' ratings track this member's and how closely, the shows they agree on, and the
/// shows the twins loved that the member hasn't seen. Nobody is named.
/// </summary>
public class TasteTwinsPageTests : PageTests
{
    private const string Path = "analytics/api/v1/me/taste-twins";

    private static TwinShow Agreed(string title) => new(Guid.NewGuid(), title, null);

    private static TwinPick Pick(string title, int loved = 6, double stars = 4.6, double? rating = 8.4) => new(Guid.NewGuid(), title, null, loved, stars, rating);

    private static string Text(IElement element) => string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static List<string> Texts(IRenderedComponent<TasteTwinsPage> cut, string selector) => [.. cut.FindAll(selector).Select(Text)];

    /// <summary>
    /// The page, opened by a member once their twins are in or have failed.
    /// </summary>
    private IRenderedComponent<TasteTwinsPage> Open()
    {
        SignIn();
        var cut = Render<TasteTwinsPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Comparing ratings…", cut.Markup));
        return cut;
    }

    [Fact]
    public void A_visitor_is_asked_to_sign_in_and_rate_and_shown_no_twins()
    {
        Service.Get(Path, new TasteTwins(40, 12, 0.86, null, [Agreed("Severance")], [Pick("Devs")]));

        var cut = Render<TasteTwinsPage>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in and rate a few shows to find your taste twins.", cut.Markup));
        Assert.DoesNotContain("Severance", cut.Markup);
        Assert.DoesNotContain("Devs", cut.Markup);
    }

    [Fact]
    public void The_twins_are_counted_with_how_closely_they_agree_and_from_how_many_ratings()
    {
        Service.Get(Path, new TasteTwins(40, 12, 0.857, null, [Agreed("Severance")], [Pick("Devs")]));

        var cut = Open();

        Assert.Contains("12 taste twins · 86% agreement on the shows you've both rated · from your 40 ratings", Texts(cut, "p"));
        Assert.Empty(cut.FindAll(".notice"));
    }

    [Fact]
    public void Too_few_twins_to_show_gives_the_reason_and_no_count_or_lists()
    {
        Service.Get(Path, new TasteTwins(3, 0, null, "Rate at least 10 shows to find your taste twins.", [], []));

        var cut = Open();

        Assert.Equal("Rate at least 10 shows to find your taste twins.", Text(cut.Find(".notice")));
        Assert.DoesNotContain("taste twins ·", cut.Markup);
        Assert.Empty(cut.FindAll("section"));
    }

    [Fact]
    public void Twins_with_no_picks_behind_them_are_counted_with_the_reason_there_are_none()
    {
        Service.Get(Path, new TasteTwins(40, 7, 0.8, "Your twins haven't loved anything you haven't seen.", [Agreed("Severance")], []));

        var cut = Open();

        Assert.Contains("7 taste twins · 80% agreement on the shows you've both rated · from your 40 ratings", Texts(cut, "p"));
        Assert.Equal("Your twins haven't loved anything you haven't seen.", Text(cut.Find(".notice")));
        Assert.Equal(["You agree on"], Texts(cut, "section h2"));
    }

    [Fact]
    public void The_shows_agreed_on_are_links_to_each()
    {
        var severance = Agreed("Severance");
        Service.Get(Path, new TasteTwins(40, 12, 0.86, null, [severance, Agreed("The Bear")], []));

        var cut = Open();

        Assert.Equal(["You agree on"], Texts(cut, "section h2"));
        Assert.Equal(["Severance", "The Bear"], Texts(cut, "section a.chip"));
        Assert.Equal($"shows/{severance.ShowId}", cut.Find("section a.chip").GetAttribute("href"));
    }

    [Fact]
    public void A_pick_says_how_many_twins_loved_it_their_stars_and_its_rating_when_it_has_one_and_links_to_itself()
    {
        var devs = Pick("Devs", loved: 6, stars: 4.62, rating: 8.44);
        Service.Get(Path, new TasteTwins(40, 12, 0.86, null, [], [devs, Pick("Station Eleven", loved: 5, stars: 5, rating: null)]));

        var cut = Open();

        Assert.Equal(["They loved, you haven't seen"], Texts(cut, "section h2"));
        Assert.Equal(["Devs Loved by 6 of your twins · ★ 4.6 · rated 8.4", "Station Eleven Loved by 5 of your twins · ★ 5.0"], Texts(cut, "ol.discovery li > div"));
        Assert.All(cut.Find("ol.discovery li").QuerySelectorAll("a"), a => Assert.Equal($"shows/{devs.ShowId}", a.GetAttribute("href")));
    }

    [Fact]
    public void Twins_that_cant_be_read_say_so_and_trying_again_reads_them()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        var alert = cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll("section"));

        Service.Get(Path, new TasteTwins(40, 12, 0.86, null, [], [Pick("Devs")]));
        alert.QuerySelector("button")!.Click();

        cut.WaitForElement("ol.discovery");
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Equal(2, Service.Queries(Path).Count);
    }

    [Fact]
    public void With_no_connection_it_says_so()
    {
        Service.Unreachable = true;

        var cut = Open();

        Assert.StartsWith("Can't connect right now. Check your connection.", Text(cut.WaitForElement("[role=alert]")), StringComparison.Ordinal);
    }

    [Fact(Skip = "BUG: with no answer from the service (a 404 the client reads as nothing) the page stays on \"Comparing ratings…\" for good and says nothing")]
    public void Twins_the_service_has_no_answer_for_say_so_and_stop_the_comparing()
    {
        // Nothing answers: the client reads the 404 as no twins at all.
        SignIn();
        var cut = Render<TasteTwinsPage>();
        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));

        cut.WaitForAssertion(() => Assert.DoesNotContain("Comparing ratings…", cut.Markup));
        Assert.NotEmpty(cut.FindAll("[role=alert]"));
    }
}
