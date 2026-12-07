using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Your TV life: every year since the member was born, with what premiered, what ended and what they watched. The
/// birth year is asked for once and kept on the device.
/// </summary>
public class TvLifePageTests : PageTests
{
    private const string Path = "analytics/api/v1/me/tv-life";
    private const string BornKey = "tv-life:born";

    private static readonly Guid Friends = Guid.NewGuid(), Er = Guid.NewGuid(), Lost = Guid.NewGuid(), Cheers = Guid.NewGuid(), Dallas = Guid.NewGuid();

    private static readonly TvLifeFacts NoFacts = new(0, null, null, null, null, 0, 0);

    private static TvLifeShow Show(Guid id, string title, bool watched = false) => new(id, title, null, null, watched);

    private static string Text(AngleSharp.Dom.IElement element) => string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static List<string> Texts(IRenderedComponent<TvLifePage> cut, string selector) => [.. cut.FindAll(selector).Select(Text)];

    /// <summary>
    /// The page as a member who gave their birth year on an earlier visit finds it, once their life is in.
    /// </summary>
    private IRenderedComponent<TvLifePage> Open(TvLife life)
    {
        SignIn();
        Device.Preferences[BornKey] = life.Born.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Service.Get(Path, life);
        var cut = Render<TvLifePage>();
        cut.WaitForElement(".life-facts");
        return cut;
    }

    [Fact]
    public void Signed_out_it_asks_to_sign_in()
    {
        var cut = Render<TvLifePage>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in to see your life in TV.", cut.Markup));
        Assert.Empty(cut.FindAll("form"));
    }

    [Fact]
    public void Nothing_is_asked_for_until_a_birth_year_is_given()
    {
        SignIn();
        Service.Get(Path, new TvLife(1985, [new TvLifeYear(1985, 0, [], [], null)], NoFacts));
        var cut = Render<TvLifePage>();
        Assert.True(cut.Find("form button").HasAttribute("disabled"));
        Assert.Empty(Service.Queries(Path));

        cut.Find("input[type=number]").Input("1985");
        Assert.False(cut.Find("form button").HasAttribute("disabled"));
        cut.Find("form").Submit();

        cut.WaitForElement(".life-facts");
        Assert.Equal(["born=1985"], Service.Queries(Path));
        Assert.Equal(["1985"], Texts(cut, "ol.life h3"));
        // Kept for the next visit.
        Assert.Equal("1985", Device.Preferences[BornKey]);
    }

    [Fact]
    public void A_birth_year_cleared_again_cant_be_sent()
    {
        SignIn();
        var cut = Render<TvLifePage>();
        cut.Find("input[type=number]").Input("1985");

        cut.Find("input[type=number]").Input("");

        Assert.True(cut.Find("form button").HasAttribute("disabled"));
    }

    [Fact]
    public void A_birth_year_kept_on_the_device_is_used_without_asking()
    {
        var cut = Open(new TvLife(1990, [], NoFacts));

        Assert.Equal(["born=1990"], Service.Queries(Path));
        Assert.Equal("1990", cut.Find("input[type=number]").GetAttribute("value"));
    }

    [Fact]
    public void The_facts_sum_up_the_years_the_shows_and_the_time()
    {
        var cut = Open(new TvLife(1990,
            [new TvLifeYear(1990, 0, [], [], null), new TvLifeYear(1991, 1, [], [], null), new TvLifeYear(2004, 14, [], [], null)],
            new TvLifeFacts(3, Show(Dallas, "Dallas"), 1978, Show(Cheers, "Cheers"), 2004, 37200, 86)));

        Assert.Equal(["3 years with TV in them", "86 shows watched", "620 h in all", "2004 your biggest year"], Texts(cut, ".life-facts > div"));
        Assert.Equal(
            ["The year you were born, Cheers premiered.", "The oldest show you've watched is Dallas (1978) · 3 of your shows are older than you."],
            Texts(cut, "section.panel p"));
        Assert.Equal([$"shows/{Cheers}", $"shows/{Dallas}"], cut.FindAll("section.panel p a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void With_nothing_older_than_the_member_the_oldest_show_says_so()
    {
        var cut = Open(new TvLife(1990, [], new TvLifeFacts(0, Show(Friends, "Friends"), 1994, null, null, 600, 4)));

        Assert.Equal(["The oldest show you've watched is Friends (1994) · nothing you've watched is older than you."], Texts(cut, "section.panel p"));
    }

    [Fact]
    public void Facts_there_is_nothing_to_say_about_are_left_out()
    {
        var cut = Open(new TvLife(1990, [], NoFacts));

        Assert.Equal(["0 years with TV in them", "0 shows watched", "0 min in all"], Texts(cut, ".life-facts > div"));
        Assert.Empty(cut.FindAll("section.panel p"));
    }

    [Fact]
    public void A_year_lists_what_premiered_and_ended_and_marks_the_shows_watched()
    {
        var cut = Open(new TvLife(1990,
            [
                new TvLifeYear(1994, 4, [Show(Friends, "Friends", watched: true), Show(Er, "ER")], [], null),
                new TvLifeYear(1993, 3, [], [Show(Cheers, "Cheers")], null)
            ], NoFacts));

        // In the order given, which is the service's to choose.
        Assert.Equal(["1994", "1993"], Texts(cut, "ol.life h3"));
        var years = cut.FindAll("ol.life > li");
        Assert.Equal(["Premiered: Friends · ER"], years[0].QuerySelectorAll(".life-row").Select(Text));
        Assert.Equal(["Ended: Cheers"], years[1].QuerySelectorAll(".life-row").Select(Text));
        Assert.Equal([$"shows/{Friends}", $"shows/{Er}", $"shows/{Cheers}"], cut.FindAll("ol.life a").Select(a => a.GetAttribute("href")));
        // The page's note says the ones watched are in bold.
        Assert.Equal(["Friends"], Texts(cut, ".life-show.watched"));
        Assert.DoesNotContain("You:", cut.Find("ol.life").TextContent);
    }

    [Fact]
    public void A_year_the_member_watched_in_says_how_much_what_they_started_and_finished_and_their_top_show()
    {
        var cut = Open(new TvLife(1990,
            [
                new TvLifeYear(2010, 20, [], [], new TvLifeYourYear(3, 2, 7200, Show(Lost, "Lost", watched: true))),
                new TvLifeYear(2011, 21, [], [], new TvLifeYourYear(1, 0, 90, null)),
                new TvLifeYear(2012, 22, [], [], new TvLifeYourYear(0, 1, 600, null))
            ], NoFacts));

        Assert.Equal(
            ["You: 120 h, started 3 shows, finished 2 · most of it Lost", "You: 1 h 30 min, started 1 show", "You: 10 h, finished 1"],
            Texts(cut, "ol.life .life-row"));
        Assert.Equal($"shows/{Lost}", cut.Find("ol.life .life-row a").GetAttribute("href"));
    }

    [Fact]
    public void A_life_that_cant_be_read_says_so_keeps_no_year_and_can_be_tried_again()
    {
        SignIn();
        Service.Fails(HttpMethod.Get, Path);
        var cut = Render<TvLifePage>();
        cut.Find("input[type=number]").Input("1985");
        cut.Find("form").Submit();
        cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll(".life-facts"));
        Assert.DoesNotContain(BornKey, Device.Preferences.Keys);

        Service.Get(Path, new TvLife(1985, [new TvLifeYear(1985, 0, [], [], null)], NoFacts));
        cut.Find("[role=alert] button").Click();

        cut.WaitForElement(".life-facts");
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Equal(["born=1985", "born=1985"], Service.Queries(Path));
    }

    [Fact]
    public void A_life_the_service_has_no_answer_for_says_so()
    {
        SignIn();
        Device.Preferences[BornKey] = "1985";

        var cut = Render<TvLifePage>();

        cut.WaitForAssertion(() => Assert.Contains("Your TV life isn't available right now.", cut.Find("[role=alert]").TextContent));
        Assert.Empty(cut.FindAll(".life-facts"));
    }
}
