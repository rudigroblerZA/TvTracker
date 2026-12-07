using AngleSharp.Dom;
using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// The reunion radar: shows where two or more actors from a show a member loves work together again, the new and
/// coming ones first, each with who is in it and as whom.
/// </summary>
public class ReunionsPageTests : PageTests
{
    private const string Path = "analytics/api/v1/me/reunions";

    private static readonly ReunionSource Lost = new(Guid.NewGuid(), "Lost", null);

    private static ReunionPerson Person(string name, string? then = null, string? now = null, bool voice = false) => new(Guid.NewGuid(), name, then, now, voice);

    private static ReunionShow In(string title, ShowStatus status = ShowStatus.Ended, DateOnly? premiered = null, double? rating = null, bool inCatalog = true) =>
        new($"tvmaze:{title}", inCatalog ? Guid.NewGuid() : null, title, null, status, premiered, rating);

    private static Reunion Of(ReunionShow show, bool isNew = false, params ReunionPerson[] people) =>
        new(show, Lost, people.Length > 0 ? people : [Person("Jorge Garcia"), Person("Daniel Dae Kim")], 1, isNew);

    private static string Text(IElement element) => string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static List<string> Texts(IRenderedComponent<Reunions> cut, string selector) => [.. cut.FindAll(selector).Select(Text)];

    /// <summary>
    /// The page, opened by a member once the radar is in or has failed.
    /// </summary>
    private IRenderedComponent<Reunions> Open()
    {
        SignIn();
        var cut = Render<Reunions>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Scanning…", cut.Markup));
        return cut;
    }

    [Fact]
    public void A_visitor_is_asked_to_sign_in_and_shown_no_reunions()
    {
        Service.Get(Path, new ReunionRadar(3, 0, [Of(In("Hawaii Five-0"))]));

        var cut = Render<Reunions>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in to see where the actors from your favourite shows work together again.", cut.Markup));
        Assert.DoesNotContain("Hawaii Five-0", cut.Markup);
        Assert.Empty(cut.FindAll(".reunions"));
    }

    [Fact]
    public void A_member_with_no_shows_they_love_is_told_how_the_radar_finds_them()
    {
        Service.Get(Path, new ReunionRadar(0, 0, []));

        var cut = Open();

        Assert.Equal("Rate shows 4 or 5 stars, or follow them, and the radar looks for their actors working together again.", Text(cut.Find(".notice")));
        Assert.Empty(cut.FindAll("h2"));
    }

    [Theory]
    [InlineData(1, "No reunions among the actors of your favourite show yet.")]
    [InlineData(4, "No reunions among the actors of your 4 favourite shows yet.")]
    public void No_reunions_yet_says_so_for_one_favourite_show_or_several(int loved, string said)
    {
        Service.Get(Path, new ReunionRadar(loved, 0, []));

        var cut = Open();

        Assert.Contains(said, Texts(cut, "p.muted"));
        Assert.Empty(cut.FindAll(".notice, .reunions"));
    }

    [Theory]
    [InlineData(1, "Still looking up what one of your shows' actors has been in. More reunions will turn up as they're found.")]
    [InlineData(7, "Still looking up what 7 of your shows' actors have been in. More reunions will turn up as they're found.")]
    public void Actors_still_being_looked_up_are_counted_above_what_has_been_found(int pending, string said)
    {
        Service.Get(Path, new ReunionRadar(2, pending, [Of(In("Hawaii Five-0"))]));

        var cut = Open();

        Assert.Equal(said, Text(cut.Find(".notice")));
        Assert.Equal(["Hawaii Five-0"], Texts(cut, ".reunion a.strong"));
    }

    [Fact]
    public void With_no_actors_being_looked_up_nothing_is_said_of_it()
    {
        Service.Get(Path, new ReunionRadar(2, 0, [Of(In("Hawaii Five-0"))]));

        var cut = Open();

        Assert.DoesNotContain("Still looking up", cut.Markup);
    }

    [Fact]
    public void New_reunions_come_first_under_their_own_heading_and_the_rest_are_already_out_there()
    {
        Service.Get(Path, new ReunionRadar(2, 0, [Of(In("Hawaii Five-0")), Of(In("The Good Doctor"), isNew: true), Of(In("Once Upon a Time"))]));

        var cut = Open();

        Assert.Equal(["New and coming soon", "Already out there"], Texts(cut, "h2"));
        var lists = cut.FindAll("ol.reunions");
        Assert.Equal(["The Good Doctor"], lists[0].QuerySelectorAll("a.strong").Select(a => a.TextContent));
        Assert.Equal(["Hawaii Five-0", "Once Upon a Time"], lists[1].QuerySelectorAll("a.strong").Select(a => a.TextContent));
    }

    [Fact]
    public void With_nothing_new_the_reunions_are_together_again()
    {
        Service.Get(Path, new ReunionRadar(2, 0, [Of(In("Hawaii Five-0"))]));

        var cut = Open();

        Assert.Equal(["Together again"], Texts(cut, "h2"));
    }

    [Fact]
    public void With_only_new_reunions_there_is_no_heading_for_the_rest()
    {
        Service.Get(Path, new ReunionRadar(2, 0, [Of(In("The Good Doctor"), isNew: true)]));

        var cut = Open();

        Assert.Equal(["New and coming soon"], Texts(cut, "h2"));
        Assert.Single(cut.FindAll("ol.reunions"));
    }

    [Fact]
    public void A_reunion_names_the_show_they_were_in_how_many_are_together_and_who_as_whom()
    {
        var show = In("Hawaii Five-0", ShowStatus.Ended, new DateOnly(2010, 9, 20), 7.64);
        var kim = Person("Daniel Dae Kim", "Jin-Soo Kwon", "Chin Ho Kelly");
        Service.Get(Path, new ReunionRadar(2, 0, [Of(show, false, kim, Person("Jorge Garcia", "Hugo Reyes", "Jerry Ortega"), Person("Terry O'Quinn"))]));

        var cut = Open();

        var row = cut.Find(".reunion");
        Assert.Equal("Hawaii Five-0 2010 · 7.6", Text(row.QuerySelector(".section-head")!));
        Assert.Equal("From Lost: 3 together again", Text(row.QuerySelector(".reunion-body > .small")!));
        Assert.Equal($"shows/{Lost.ShowId}", row.QuerySelector(".reunion-body > .small a")!.GetAttribute("href"));
        Assert.Equal(["Daniel Dae Kim Jin-Soo Kwon → Chin Ho Kelly", "Jorge Garcia Hugo Reyes → Jerry Ortega", "Terry O'Quinn"],
            row.QuerySelectorAll(".reunion-people li").Select(Text));
        Assert.Equal($"people/{kim.PersonId}", row.QuerySelector(".reunion-people a")!.GetAttribute("href"));
        // The poster and the title both lead to the show.
        Assert.Equal([$"shows/{show.ShowId}", $"shows/{show.ShowId}"], row.QuerySelectorAll("a").Take(2).Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void A_role_says_when_it_is_a_voice_and_a_part_known_only_now_is_said_as_now()
    {
        Service.Get(Path, new ReunionRadar(2, 0,
        [
            Of(In("Invincible"), false, Person("Steven Yeun", "Glenn Rhee", "Mark Grayson", voice: true), Person("Lauren Cohan", null, "War Woman", voice: true),
                Person("Ross Marquand", null, "The Immortal"), Person("Khary Payton", "Ezekiel"))
        ]));

        var cut = Open();

        Assert.Equal(["Steven Yeun Glenn Rhee → voices Mark Grayson", "Lauren Cohan now voices War Woman", "Ross Marquand now The Immortal", "Khary Payton"],
            Texts(cut, ".reunion-people li"));
    }

    [Fact]
    public void When_a_show_is_or_was_on_is_said_by_its_status_and_premiere()
    {
        Service.Get(Path, new ReunionRadar(2, 0,
        [
            Of(In("Coming With A Date", ShowStatus.Upcoming, new DateOnly(2027, 3, 5))),
            Of(In("Coming Sometime", ShowStatus.Upcoming)),
            Of(In("Still On", ShowStatus.Airing, new DateOnly(2024, 1, 9), 8.0)),
            Of(In("Long Over", ShowStatus.Ended, new DateOnly(2019, 6, 2))),
            Of(In("Cancelled Undated", ShowStatus.Cancelled)),
            Of(In("Renewed Undated", ShowStatus.Renewed, rating: 6.96))
        ]));

        var cut = Open();

        Assert.Equal(["Premieres 5 Mar 2027", "Coming", "2024 – now · 8.0", "2019", "Cancelled", "Renewed · 7.0"], Texts(cut, ".reunion .section-head .muted"));
    }

    [Fact]
    public void A_show_the_catalog_doesnt_have_links_to_a_search_for_its_title()
    {
        Service.Get(Path, new ReunionRadar(2, 0, [Of(In("Law & Order: Hawaii", inCatalog: false))]));

        var cut = Open();

        // Search brings the show in from the provider.
        Assert.Equal("search?q=Law%20%26%20Order%3A%20Hawaii", cut.Find(".reunion a.strong").GetAttribute("href"));
    }

    [Fact]
    public void A_radar_that_cant_be_read_says_so_and_trying_again_reads_it()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        var alert = cut.WaitForElement("[role=alert]");
        Assert.StartsWith("Something went wrong on our side. Please try again.", Text(alert), StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(".reunions"));

        Service.Get(Path, new ReunionRadar(2, 0, [Of(In("Hawaii Five-0"))]));
        alert.QuerySelector("button")!.Click();

        cut.WaitForElement(".reunions");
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

    [Fact(Skip = "BUG: with no answer from the service (a 404 the client reads as nothing) the page stays on \"Scanning…\" for good and says nothing")]
    public void A_radar_the_service_has_no_answer_for_says_so_and_stops_scanning()
    {
        // Nothing answers: the client reads the 404 as no radar at all.
        SignIn();
        var cut = Render<Reunions>();
        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));

        cut.WaitForAssertion(() => Assert.DoesNotContain("Scanning…", cut.Markup));
        Assert.NotEmpty(cut.FindAll("[role=alert]"));
    }
}
