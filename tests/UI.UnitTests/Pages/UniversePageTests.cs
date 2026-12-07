using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// A shared universe, opened from one of its shows, in its three views: how the shows fit in time, every episode in
/// the order it aired with the member's place in it, and which shows are linked to which and by whom. The view, and
/// the shows left out of the watch order, are held in the address.
/// </summary>
public partial class UniversePageTests : PageTests
{
    private const string Watched = "tracking/api/v1/watched";

    private static readonly ShowSummary Fire = Show("Chicago Fire", 2012, "NBC"), Pd = Show("Chicago P.D.", 2014, "NBC"), Med = Show("Chicago Med", 2015, "NBC");

    private static readonly string Path = $"catalog/api/v1/shows/{Fire.Id}/universe", Order = $"catalog/api/v1/shows/{Fire.Id}/universe/watch-order";

    private static readonly Guid Jesse = Guid.NewGuid(), Jason = Guid.NewGuid();

    private static readonly SharedCharacter Casey = new(Jesse, "Jesse Spencer", null, "Matthew Casey"), Voight = new(Jason, "Jason Beghe", null, "Hank Voight");

    // The watch order's episodes: three of Fire and one of P.D. over two years, the last two a crossover.
    private static readonly WatchOrderEpisode Pilot = Episode(Fire, 1, 1, "Pilot", On(2012, 10, 10), 42), Mon = Episode(Fire, 1, 2, "Mon Amour", On(2012, 10, 17), 48),
        Stepping = Episode(Pd, 1, 1, "Stepping Stone", On(2014, 1, 8), 45, "Infection"), Tonight = Episode(Fire, 2, 1, "A Problem House", On(2014, 1, 15), null, "Infection");

    private static ShowSummary Show(string title, int? year = null, string? network = null, ShowStatus status = ShowStatus.Ended) =>
        new(Guid.NewGuid(), title, null, year, status, network, []);

    private static DateTimeOffset On(int year, int month = 1, int day = 1) => new(year, month, day, 0, 0, 0, TimeSpan.Zero);

    private static TimelineSeason Season(int number, DateTimeOffset from, DateTimeOffset to, int episodes = 10, int? aired = null) => new(number, from, to, episodes, aired ?? episodes);

    /// <summary>
    /// A show that ran a season a year from <paramref name="from"/> to <paramref name="to"/>.
    /// </summary>
    private static UniverseShow Ran(ShowSummary show, DateTimeOffset from, DateTimeOffset to, int characters = 0) =>
        new(show, characters, [.. Enumerable.Range(0, to.Year - from.Year + 1).Select(i => Season(i + 1, i == 0 ? from : On(from.Year + i), i == to.Year - from.Year ? to : On(from.Year + i, 12)))]);

    private static UniverseLink Link(ShowSummary a, ShowSummary b, string kind, params SharedCharacter[] characters) => new(a.Id, b.Id, kind, characters);

    private static Universe Of(IReadOnlyList<UniverseShow> shows, params UniverseLink[] links) => new(Guid.NewGuid(), "One Chicago", shows, links);

    /// <summary>
    /// Fire and P.D., both over, linked by one crossover character.
    /// </summary>
    private static Universe Chicago => Of([Ran(Fire, On(2012, 10), On(2018, 5), 1), Ran(Pd, On(2014, 1), On(2019, 5), 1)], Link(Fire, Pd, "crossover", Voight));

    private static WatchOrderEpisode Episode(ShowSummary show, int season, int number, string title, DateTimeOffset airs, int? minutes = 42, string? crossover = null) =>
        new(Guid.NewGuid(), show.Id, season, number, title, airs, minutes, crossover);

    private static WatchOrder InOrder(int undated = 0, params WatchOrderEpisode[] episodes) => new(Guid.NewGuid(), "One Chicago", [Fire, Pd], episodes, undated);

    private static WatchOrder Episodes => InOrder(0, Pilot, Mon, Stepping, Tonight);

    private void Seen(ShowSummary show, params WatchOrderEpisode[] episodes) =>
        Service.Get($"tracking/api/v1/progress/{show.Id}", new ShowProgress(show.Id, WatchStatus.Watching, 0, 0, episodes.Length, 0, null, [], [.. episodes.Select(e => e.Id)]));

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <summary>
    /// What is read of an element: its pieces of text a space apart, without the initials a picture stands in with.
    /// </summary>
    private static string Text(IElement element) => string.Join(' ', element.Descendants<IText>()
        .Where(t => t.ParentElement!.Closest("[aria-hidden=true], .poster") is null)
        .Select(t => Spaces().Replace(t.Data, " ").Trim())
        .Where(t => t.Length > 0));

    private NavigationManager Address => Services.GetRequiredService<NavigationManager>();

    /// <summary>
    /// What the address holds after the page's own, as the page put it there.
    /// </summary>
    private string Held => Uri.UnescapeDataString(new Uri(Address.Uri).Query);

    /// <summary>
    /// The universe opened from Chicago Fire's page with <paramref name="query"/> in the address, once what the view
    /// shows is in or has failed.
    /// </summary>
    private IRenderedComponent<UniversePage> Open(Universe? universe = null, string query = "")
    {
        if (universe is not null)
        {
            Service.Get(Path, universe);
        }
        Address.NavigateTo($"universes/{Fire.Id}{query}");
        var cut = Render<UniversePage>(p => p.Add(x => x.Id, Fire.Id));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    /// <summary>
    /// The watch order, opened by a member (or a visitor) once it is in.
    /// </summary>
    private IRenderedComponent<UniversePage> OpenOrder(WatchOrder? order = null, bool signedIn = true, string hide = "")
    {
        if (signedIn)
        {
            SignIn();
        }
        Service.Get(Order, order ?? Episodes);
        return Open(Chicago, "?view=order" + (hide.Length > 0 ? $"&hide={hide}" : ""));
    }

    private static IElement Tab(IRenderedComponent<UniversePage> cut, string name) => cut.FindAll("[role=tab]").Single(t => Text(t) == name);

    private static string Summary(IRenderedComponent<UniversePage> cut) => Text(cut.Find("h1").NextElementSibling!);

    private static List<string> Timeline(IRenderedComponent<UniversePage> cut) => [.. cut.FindAll(".timeline-label").Select(Text)];

    private static List<string> Map(IRenderedComponent<UniversePage> cut) => [.. cut.FindAll(".universe-row").Select(r => $"{Text(r)}{(r.GetAttribute("aria-pressed") == "true" ? ", chosen" : "")}")];

    /// <summary>
    /// Each year of the watch order as its heading and whether it is open.
    /// </summary>
    private static List<string> Years(IRenderedComponent<UniversePage> cut) =>
        [.. cut.FindAll(".watch-order-year-head").Select(h => $"{Text(h)}{(h.GetAttribute("aria-expanded") == "true" ? ", open" : "")}")];

    private static List<string> YearNames(IRenderedComponent<UniversePage> cut) => [.. cut.FindAll(".watch-order-year-head .strong").Select(Text)];

    /// <summary>
    /// What the timeline says of the shows being on at once, if it says anything.
    /// </summary>
    private static string? Together(IRenderedComponent<UniversePage> cut) => cut.FindAll("p.small").Select(Text).FirstOrDefault(t => t.Contains("on air together", StringComparison.Ordinal));

    private static List<string> Listed(IRenderedComponent<UniversePage> cut) => [.. cut.FindAll(".watch-order-row").Select(Text)];

    private static IElement? Button(IRenderedComponent<UniversePage> cut, string text) => cut.FindAll("button").FirstOrDefault(b => Text(b) == text);

    [Fact]
    public void A_show_in_no_universe_is_said_to_be_in_none()
    {
        var cut = Open();

        Assert.Contains("This show isn't part of a franchise or shared universe in the catalog.", cut.Markup);
        Assert.Empty(cut.FindAll("h1"));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_universe_that_cant_be_read_says_so_and_trying_again_reads_it()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        var alert = cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll("h1"));
        Assert.DoesNotContain("isn't part of a franchise", cut.Markup);

        Service.Get(Path, Chicago);
        alert.QuerySelector("button")!.Click();

        cut.WaitForAssertion(() => Assert.Equal("One Chicago universe", cut.Find("h1").TextContent));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact(Skip = "BUG: going on to a universe that can't be read leaves the one before on the page, under the error")]
    public void Going_on_to_a_universe_that_cant_be_read_doesnt_leave_the_one_before_in_its_place()
    {
        var cut = Open(Chicago);
        Service.Fails(HttpMethod.Get, $"catalog/api/v1/shows/{Med.Id}/universe");

        cut.Render(p => p.Add(x => x.Id, Med.Id));

        cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll("h1"));
        Assert.Empty(Timeline(cut));
    }

    [Fact]
    public void Going_on_to_another_shows_universe_reads_that_one()
    {
        var cut = Open(Chicago);
        Service.Get($"catalog/api/v1/shows/{Med.Id}/universe", Chicago with { Name = "Gaffney" });

        cut.Render(p => p.Add(x => x.Id, Med.Id));

        cut.WaitForAssertion(() => Assert.Equal("Gaffney universe", cut.Find("h1").TextContent));
    }

    [Fact]
    public void The_heading_names_the_universe_and_links_back_to_them_all()
    {
        var cut = Open(Chicago);

        Assert.Equal("One Chicago universe", cut.Find("h1").TextContent);
        Assert.Equal("universes", cut.Find("a").GetAttribute("href"));
        Assert.Equal("← All universes", Text(cut.Find("a")));
    }

    [Fact]
    public void The_summary_counts_the_shows_their_years_and_the_characters_that_link_them_each_once()
    {
        // Casey is in both links, and once under a name in other letters: one character. Voight makes two.
        var cut = Open(Of([Ran(Fire, On(2012, 10), On(2018, 5)), Ran(Pd, On(2014, 1), On(2019, 5)), Ran(Med, On(2015, 11), On(2017, 5))],
            Link(Fire, Pd, "crossover", Casey, Voight), Link(Fire, Med, "crossover", Casey with { Character = "MATTHEW CASEY" })));

        Assert.Equal("3 shows, 2012–2019, linked by 2 characters played by the same actors.", Summary(cut));
    }

    [Fact]
    public void While_any_show_is_still_on_the_years_run_to_now()
    {
        var cut = Open(Of([Ran(Fire, On(2012, 10), On(2018, 5)), Ran(Pd with { Status = ShowStatus.Renewed }, On(2014, 1), On(2019, 5))], Link(Fire, Pd, "crossover", Casey, Voight)));

        Assert.Equal("2 shows, 2012–now, linked by 2 characters played by the same actors.", Summary(cut));
    }

    [Fact]
    public void A_franchise_is_said_to_be_one_by_name_and_shows_without_dates_go_by_their_year()
    {
        var law = Show("Law & Order", 1990);
        var svu = Show("Law & Order: SVU", 1990);

        var cut = Open(Of([new UniverseShow(law, 0), new UniverseShow(svu, 0)], Link(law, svu, "franchise")));

        // Both from the one year, so the year alone.
        Assert.Equal("2 shows, 1990, one franchise by name and makers.", Summary(cut));
    }

    [Fact]
    public void A_franchise_that_shares_characters_too_is_linked_by_both()
    {
        var cut = Open(Of([Ran(Fire, On(2012, 10), On(2018, 5)), Ran(Pd, On(2014, 1), On(2019, 5)), Ran(Med, On(2015, 11), On(2017, 5))],
            Link(Fire, Pd, "franchise"), Link(Fire, Med, "crossover", Casey, Voight)));

        Assert.Equal("3 shows, 2012–2019, linked by name and by 2 characters played by the same actors.", Summary(cut));
    }

    [Fact(Skip = "BUG: one shared character is counted as \"1 characters played by the same actors\"")]
    public void One_shared_character_is_not_characters()
    {
        var cut = Open(Chicago);

        Assert.Equal("2 shows, 2012–2019, linked by 1 character played by the same actor.", Summary(cut));
    }

    [Fact(Skip = "BUG: with no year known for any show the summary reads \"2 shows, , one franchise…\"")]
    public void With_no_years_known_the_summary_leaves_them_out()
    {
        var law = Show("Law & Order");
        var svu = Show("Law & Order: SVU");

        var cut = Open(Of([new UniverseShow(law, 0), new UniverseShow(svu, 0)], Link(law, svu, "franchise")));

        Assert.Equal("2 shows, one franchise by name and makers.", Summary(cut));
    }

    [Fact(Skip = "BUG: the tabs carry aria-selected with no value (and none at all when not selected), where \"true\" and \"false\" are meant")]
    public void The_tabs_say_which_view_is_selected()
    {
        var cut = Open(Chicago);

        Assert.Equal(["Timeline", "Watch order", "Links"], cut.FindAll("[role=tab]").Select(Text));
        Assert.Equal(["true", "false", "false"], cut.FindAll("[role=tab]").Select(t => t.GetAttribute("aria-selected")));
    }

    [Fact]
    public void The_timeline_is_the_view_a_universe_opens_in_and_the_tabs_keep_the_view_in_the_address()
    {
        Service.Get(Order, Episodes);
        var cut = Open(Chicago);
        Assert.Equal("active", Tab(cut, "Timeline").ClassName);
        Assert.NotEmpty(Timeline(cut));

        Tab(cut, "Links").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(Map(cut)));
        Assert.Equal("?view=map", Held);
        Assert.Equal("active", Tab(cut, "Links").ClassName);
        Assert.Empty(Timeline(cut));

        Tab(cut, "Watch order").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(Years(cut)));
        Assert.Equal("?view=order", Held);
        Assert.Empty(Map(cut));

        Tab(cut, "Timeline").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(Timeline(cut)));
        Assert.Equal("", Held);
    }

    [Fact]
    public void A_view_the_address_names_that_there_isnt_is_the_timeline()
    {
        var cut = Open(Chicago, "?view=grid");

        Assert.NotEmpty(Timeline(cut));
        Assert.Equal("active", Tab(cut, "Timeline").ClassName);
    }

    [Fact]
    public void The_timeline_has_the_shows_in_the_order_they_started_each_with_its_years_seasons_and_how_long_after_the_first()
    {
        var late = Show("Chicago Justice");
        var same = Show("Chicago Sidebar");

        // Given out of order; a show that ran within one year gives that year once.
        var cut = Open(Of([Ran(late, On(2017, 3), On(2017, 5)), Ran(Pd, On(2014, 1), On(2019, 5)), Ran(Fire, On(2012, 10), On(2018, 5)), Ran(Med, On(2013, 10), On(2015, 5)),
            Ran(same, On(2012, 10, 30), On(2013, 2)), Ran(Show("Chicago Extra"), On(2012, 11), On(2012, 12)), Ran(Show("Chicago Shorts"), On(2013, 3), On(2013, 4))]));

        Assert.Equal(["Chicago Fire 2012–2018 · 7 seasons", "Chicago Sidebar 2012–2013 · 2 seasons · the same month as Chicago Fire", "Chicago Extra 2012 · 1 season · 1 month after Chicago Fire",
            "Chicago Shorts 2013 · 1 season · 5 months after Chicago Fire", "Chicago Med 2013–2015 · 3 seasons · 1 year after Chicago Fire",
            "Chicago P.D. 2014–2019 · 6 seasons · 1 year 3 months after Chicago Fire", "Chicago Justice 2017 · 1 season · 4 years 5 months after Chicago Fire"], Timeline(cut));
        Assert.Equal($"shows/{Fire.Id}", cut.Find(".timeline-label a").GetAttribute("href"));
    }

    [Fact]
    public void A_show_still_running_has_no_last_year_and_is_marked_as_going_on()
    {
        var recent = DateTimeOffset.UtcNow.AddDays(-40);

        var cut = Open(Of([Ran(Fire with { Status = ShowStatus.Airing }, On(2012, 10), recent), Ran(Pd, On(2014, 1), On(2019, 5))]));

        Assert.StartsWith("Chicago Fire 2012– · ", Timeline(cut)[0], StringComparison.Ordinal);
        Assert.Equal("Still running", Assert.Single(cut.FindAll(".timeline-ongoing")).GetAttribute("title"));
    }

    [Fact]
    public void A_show_not_ended_that_hasnt_aired_for_years_isnt_taken_to_be_going_on()
    {
        var cut = Open(Of([Ran(Fire with { Status = ShowStatus.Airing }, On(2012, 10), On(2014, 5)), Ran(Pd, On(2014, 1), On(2019, 5))]));

        Assert.Equal("Chicago Fire 2012–2014 · 3 seasons", Timeline(cut)[0]);
        Assert.Empty(cut.FindAll(".timeline-ongoing"));
    }

    [Fact]
    public void Shows_without_episode_dates_are_left_off_the_timeline_and_with_none_dated_it_says_so()
    {
        var cut = Open(Of([Ran(Fire, On(2012, 10), On(2018, 5)), new UniverseShow(Pd, 0), new UniverseShow(Med, 0, [])]));
        Assert.Equal(["Chicago Fire 2012–2018 · 7 seasons"], Timeline(cut));

        var none = Open(Of([new UniverseShow(Pd, 0), new UniverseShow(Med, 0, [])]));

        Assert.Contains("None of these shows have episode dates yet.", none.Markup);
        Assert.Empty(Timeline(none));
    }

    [Fact]
    public void The_timeline_says_when_the_most_shows_were_on_together()
    {
        // All of them at once, between the last to start and the first to end.
        var all = Open(Of([Ran(Fire, On(2012, 10), On(2018, 5)), Ran(Pd, On(2014, 1), On(2019, 5)), Ran(Med, On(2015, 11), On(2017, 5))]));
        Assert.Equal("All 3 on air together from November 2015 to May 2017.", Together(all));

        // Med had ended before P.D. began.
        var some = Open(Of([Ran(Fire, On(2012, 10), On(2018, 5)), Ran(Pd, On(2016, 1), On(2019, 5)), Ran(Med, On(2013, 11), On(2015, 5))]));
        Assert.Equal("2 of these shows on air together from November 2013 to May 2015.", Together(some));
    }

    [Fact]
    public void Shows_still_on_together_are_on_since_the_last_of_them_began_and_shows_that_never_overlapped_say_nothing()
    {
        var recent = DateTimeOffset.UtcNow.AddDays(-40);
        var still = Open(Of([Ran(Fire with { Status = ShowStatus.Airing }, On(2012, 10), recent), Ran(Pd with { Status = ShowStatus.Renewed }, On(2014, 1), recent)]));
        Assert.Equal("All 2 on air together since January 2014.", Together(still));

        var apart = Open(Of([Ran(Fire, On(2012, 10), On(2013, 5)), Ran(Pd, On(2014, 1), On(2019, 5))]));

        Assert.Null(Together(apart));
    }

    [Fact]
    public void A_season_says_its_dates_and_episodes_when_pointed_at()
    {
        var ahead = DateTimeOffset.UtcNow.AddYears(1);
        var cut = Open(Of([new UniverseShow(Fire with { Status = ShowStatus.Airing }, 0,
            [Season(1, On(2012, 10), On(2013, 5), 24), Season(2, On(2013, 9, 2), On(2013, 9, 30), 1), Season(3, DateTimeOffset.UtcNow.AddYears(-1), ahead, 10, 7)])]));

        var seasons = cut.FindAll(".timeline-season").Select(s => s.GetAttribute("title")).Distinct().ToList();
        Assert.Equal(3, seasons.Count);
        Assert.Equal("Chicago Fire, season 1: Oct 2012 – May 2013 · 24 episodes", seasons[0]);
        Assert.Equal("Chicago Fire, season 2: Sep 2013 · 1 episode", seasons[1]);
        Assert.EndsWith($"{ahead:MMM yyyy} · 10 episodes (3 still to air)", seasons[2], StringComparison.Ordinal);
        // The season on now is drawn twice, as what has aired and what is to come.
        Assert.Equal(4, cut.FindAll(".timeline-season").Count);
        Assert.Single(cut.FindAll(".timeline-season.scheduled"));
    }

    [Fact]
    public void The_links_list_each_show_with_what_is_known_of_it_and_how_many_characters_it_shares()
    {
        var bare = Show("Chicago Justice", status: ShowStatus.Cancelled);

        var cut = Open(Of([new UniverseShow(Fire with { Status = ShowStatus.Airing }, 3), new UniverseShow(Pd, 1), new UniverseShow(bare, 0)],
            Link(Fire, Pd, "crossover", Voight)), "?view=map");

        Assert.Equal(["Chicago Fire 2012 · NBC · Airing 3 shared characters, chosen", "Chicago P.D. 2014 · NBC · Ended 1 shared character", "Chicago Justice Cancelled same franchise"], Map(cut));
        Assert.Contains("Select a show to see its links.", cut.Markup);
    }

    [Fact]
    public void The_show_the_universe_was_opened_from_starts_chosen_with_its_links_and_who_they_share()
    {
        var cut = Open(Of([new UniverseShow(Fire, 2), new UniverseShow(Pd, 2), new UniverseShow(Med with { Year = null }, 1)],
            Link(Fire, Med, "crossover", Casey), Link(Fire, Pd, "crossover", Casey, Voight), Link(Pd, Med, "crossover", Voight)), "?view=map");

        var detail = cut.Find(".universe-detail");
        Assert.Equal("Chicago Fire", detail.QuerySelector("h2")!.TextContent);
        Assert.Equal($"shows/{Fire.Id}", detail.QuerySelector(".section-head a")!.GetAttribute("href"));
        // The link that shares the most first, and not the link between the other two.
        Assert.Equal(["Crossover with Chicago P.D. (2014)", "Crossover with Chicago Med"], detail.QuerySelectorAll("h3").Select(Text));
        Assert.Equal([$"shows/{Pd.Id}", $"shows/{Med.Id}"], detail.QuerySelectorAll("h3 a").Select(a => a.GetAttribute("href")));
        Assert.Equal(["Matthew Casey Jesse Spencer", "Hank Voight Jason Beghe", "Matthew Casey Jesse Spencer"], detail.QuerySelectorAll(".universe-characters li").Select(Text));
        Assert.Equal($"people/{Jesse}", detail.QuerySelector(".universe-characters a")!.GetAttribute("href"));
    }

    [Fact]
    public void Choosing_another_show_shows_its_links_and_choosing_it_again_shows_none()
    {
        var cut = Open(Chicago, "?view=map");

        cut.FindAll(".universe-row")[1].Click();

        Assert.Equal("Chicago P.D.", cut.Find(".universe-detail h2").TextContent);
        Assert.Equal(["Chicago Fire 2012 · NBC · Ended 1 shared character", "Chicago P.D. 2014 · NBC · Ended 1 shared character, chosen"], Map(cut));

        cut.FindAll(".universe-row")[1].Click();

        Assert.Empty(cut.FindAll(".universe-detail"));
        Assert.DoesNotContain(Map(cut), r => r.EndsWith(", chosen", StringComparison.Ordinal));
    }

    [Fact]
    public void A_link_is_named_from_the_side_of_the_show_chosen()
    {
        var sequel = Show("Chicago Fire: Next Shift", 2020);
        var revival = Show("Chicago Fire Returns", 2024);
        var cousin = Show("Chicago Law", 2016);
        var cut = Open(Of([new UniverseShow(Fire, 0), new UniverseShow(sequel, 0), new UniverseShow(revival, 0), new UniverseShow(cousin, 0)],
            Link(Fire, sequel, "continuation"), Link(Fire, revival, "revival"), Link(Fire, cousin, "franchise")), "?view=map");
        Assert.Equal(["Continues in Chicago Fire: Next Shift (2020)", "Revived as Chicago Fire Returns (2024)", "Same franchise as Chicago Law (2016)"],
            cut.FindAll(".universe-detail h3").Select(Text));

        cut.FindAll(".universe-row")[1].Click();
        Assert.Equal(["Continues from Chicago Fire (2012)"], cut.FindAll(".universe-detail h3").Select(Text));

        cut.FindAll(".universe-row")[2].Click();
        Assert.Equal(["Revival of Chicago Fire (2012)"], cut.FindAll(".universe-detail h3").Select(Text));

        cut.FindAll(".universe-row")[3].Click();
        Assert.Equal(["Same franchise as Chicago Fire (2012)"], cut.FindAll(".universe-detail h3").Select(Text));
    }

    [Fact]
    public void A_visitor_sees_the_watch_order_by_year_with_the_first_year_open_and_is_asked_to_sign_in_to_keep_their_place()
    {
        var cut = OpenOrder(signedIn: false);

        Assert.Contains("Sign in to keep your place and tick episodes off as you go.", cut.Markup);
        Assert.Equal(["2012 2 episodes, open", "2014 2 episodes · crossover"], Years(cut));
        Assert.Equal(["Chicago Fire S01E01 · Pilot 10 Oct 2012 · 42 min", "Chicago Fire S01E02 · Mon Amour 17 Oct 2012 · 48 min"], Listed(cut));
        Assert.Equal([$"episodes/{Pilot.Id}", $"episodes/{Mon.Id}"], cut.FindAll(".watch-order-row a").Select(a => a.GetAttribute("href")));
        // Nothing to tick but the shows to include.
        Assert.Empty(cut.FindAll(".watch-order-row input"));
        Assert.Empty(cut.FindAll(".watch-order-next"));
        Assert.DoesNotContain($"GET tracking/api/v1/progress/{Fire.Id}", Service.Calls);
    }

    [Fact]
    public void A_year_opens_and_closes_and_a_crossover_episode_names_its_crossover()
    {
        var cut = OpenOrder(signedIn: false);

        cut.FindAll(".watch-order-year-head")[1].Click();
        cut.FindAll(".watch-order-year-head")[0].Click();

        Assert.Equal(["2012 2 episodes", "2014 2 episodes · crossover, open"], Years(cut));
        // An episode whose length isn't known gives its date alone.
        Assert.Equal(["Chicago P.D. S01E01 · Stepping Stone 8 Jan 2014 · 45 min Crossover: Infection", "Chicago Fire S02E01 · A Problem House 15 Jan 2014 Crossover: Infection"], Listed(cut));
    }

    [Fact(Skip = "BUG: a year with one episode is headed \"1 episodes\"")]
    public void A_year_with_one_episode_says_episode()
    {
        var cut = OpenOrder(InOrder(0, Pilot, Stepping), signedIn: false);

        Assert.Equal(["2012 1 episode, open", "2014 1 episode · crossover"], Years(cut));
    }

    [Fact]
    public void A_member_sees_how_much_they_have_watched_what_is_next_and_the_year_it_is_in_open()
    {
        Seen(Fire, Pilot, Mon);

        var cut = OpenOrder();

        Assert.DoesNotContain("Sign in to keep your place", cut.Markup);
        // Stepping Stone's 45 minutes; the length of the last isn't known.
        Assert.Equal("2 of 4 aired episodes watched · 45 min left Next up Chicago P.D. S01E01 · Stepping Stone Mark watched Show in list", Text(cut.Find(".watch-order-next")));
        Assert.Equal($"episodes/{Stepping.Id}", cut.Find(".watch-order-next a").GetAttribute("href"));
        var bar = cut.Find(".watch-order-next progress");
        Assert.Equal(("2", "4"), (bar.GetAttribute("value"), bar.GetAttribute("max")));
        Assert.Equal(["2012 2 episodes · 2 watched", "2014 2 episodes · 0 watched · crossover, open"], Years(cut));
        Assert.Equal(["Watched Chicago P.D. S01E01", "Watched Chicago Fire S02E01"], cut.FindAll(".watch-order-row input").Select(i => i.GetAttribute("aria-label")));
        Assert.All(cut.FindAll(".watch-order-row input"), i => Assert.False(i.HasAttribute("checked")));
    }

    [Fact]
    public void A_member_who_hasnt_started_starts_at_the_first_year()
    {
        var cut = OpenOrder();

        Assert.Equal(["2012 2 episodes · 0 watched, open", "2014 2 episodes · 0 watched · crossover"], Years(cut));
        Assert.StartsWith("0 of 4 aired episodes watched · 2 h left Next up Chicago Fire S01E01 · Pilot", Text(cut.Find(".watch-order-next")), StringComparison.Ordinal);
    }

    [Fact]
    public void Marking_the_next_one_watched_tells_the_service_and_moves_on_to_the_one_after()
    {
        Seen(Fire, Pilot);
        var cut = OpenOrder();

        Button(cut, "Mark watched")!.Click();

        cut.WaitForAssertion(() => Assert.StartsWith("2 of 4 aired episodes watched · 45 min left Next up Chicago P.D. S01E01 · Stepping Stone", Text(cut.Find(".watch-order-next")), StringComparison.Ordinal));
        var sent = Assert.Single(Service.Sent(HttpMethod.Post, Watched));
        Assert.StartsWith($$"""{"episodeIds":["{{Mon.Id}}"],"showId":null,"seasonNumber":null,"upToEpisodeId":null,"watchedAtUtc":"20""", sent, StringComparison.Ordinal);
        Assert.Equal(["2012 2 episodes · 2 watched, open", "2014 2 episodes · 0 watched · crossover"], Years(cut));
        Assert.All(cut.FindAll(".watch-order-row input"), i => Assert.True(i.HasAttribute("checked")));
    }

    [Fact]
    public void Show_in_list_opens_the_year_of_the_next_one_and_goes_to_it()
    {
        Seen(Fire, Pilot);
        var cut = OpenOrder();
        Button(cut, "Mark watched")!.Click();
        cut.WaitForAssertion(() => Assert.Contains("Stepping Stone", Text(cut.Find(".watch-order-next"))));

        Button(cut, "Show in list")!.Click();

        cut.WaitForAssertion(() => Assert.Equal(["2012 2 episodes · 2 watched, open", "2014 2 episodes · 0 watched · crossover, open"], Years(cut)));
        cut.WaitForAssertion(() => Assert.EndsWith("?view=order#year-2014", Address.Uri, StringComparison.Ordinal));
        Assert.NotNull(cut.Find("#year-2014"));
    }

    [Fact]
    public void Up_to_here_marks_that_episode_and_every_unwatched_one_before_it()
    {
        Seen(Fire, Mon);
        var cut = OpenOrder();
        cut.FindAll(".watch-order-year-head")[1].Click();
        // Offered on what isn't watched yet: the pilot and the two of 2014.
        Assert.Equal(3, cut.FindAll(".watch-order-upto").Count);

        cut.FindAll(".watch-order-upto")[1].Click();

        cut.WaitForAssertion(() => Assert.StartsWith("3 of 4 aired episodes watched", Text(cut.Find(".watch-order-next")), StringComparison.Ordinal));
        var sent = Assert.Single(Service.Sent(HttpMethod.Post, Watched));
        Assert.StartsWith($$"""{"episodeIds":["{{Pilot.Id}}","{{Stepping.Id}}"],""", sent, StringComparison.Ordinal);
        Assert.Single(cut.FindAll(".watch-order-upto"));
    }

    [Fact]
    public void Ticking_an_episode_marks_it_watched_and_unticking_it_takes_that_back()
    {
        Seen(Fire, Pilot);
        var cut = OpenOrder();

        cut.Find($"input[aria-label='Watched Chicago Fire S01E02']").Change(true);

        cut.WaitForAssertion(() => Assert.StartsWith("2 of 4 aired episodes watched", Text(cut.Find(".watch-order-next")), StringComparison.Ordinal));
        Assert.StartsWith($$"""{"episodeIds":["{{Mon.Id}}"],""", Assert.Single(Service.Sent(HttpMethod.Post, Watched)), StringComparison.Ordinal);

        cut.Find($"input[aria-label='Watched Chicago Fire S01E01']").Change(false);

        cut.WaitForAssertion(() => Assert.StartsWith("1 of 4 aired episodes watched · 1 h 27 min left Next up Chicago Fire S01E01 · Pilot", Text(cut.Find(".watch-order-next")), StringComparison.Ordinal));
        Assert.Contains($"DELETE {Watched}/{Pilot.Id}", Service.Calls);
        Assert.Single(Service.Sent(HttpMethod.Post, Watched));
    }

    [Fact]
    public void An_episode_that_cant_be_marked_stays_unwatched_and_the_page_says_so()
    {
        Service.Fails(HttpMethod.Post, Watched);
        var cut = OpenOrder();

        Button(cut, "Mark watched")!.Click();

        cut.WaitForElement("[role=alert]");
        Assert.StartsWith("0 of 4 aired episodes watched", Text(cut.Find(".watch-order-next")), StringComparison.Ordinal);
        Assert.False(Button(cut, "Mark watched")!.HasAttribute("disabled"));
    }

    [Fact]
    public void A_member_who_has_seen_it_all_is_told_so_with_the_last_year_open()
    {
        Seen(Fire, Pilot, Mon, Tonight);
        Seen(Pd, Stepping);

        var cut = OpenOrder();

        Assert.Equal("4 of 4 aired episodes watched · 0 min left You're caught up on all of it.", Text(cut.Find(".watch-order-next")));
        Assert.Equal(["2012 2 episodes · 2 watched", "2014 2 episodes · 2 watched · crossover, open"], Years(cut));
        Assert.Empty(cut.FindAll(".watch-order-upto"));
        Assert.Null(Button(cut, "Mark watched"));
    }

    [Fact]
    public void An_episode_still_to_air_says_when_and_cant_be_ticked_or_counted()
    {
        var airs = new DateTimeOffset(DateTimeOffset.UtcNow.Year + 1, 3, 4, 0, 0, 0, TimeSpan.Zero);
        var soon = Episode(Fire, 3, 1, "Not Yet", airs);
        Seen(Fire, Pilot);

        var cut = OpenOrder(InOrder(0, Pilot, soon));

        Assert.Equal("1 of 1 aired episodes watched · 0 min left You're caught up on all of it.", Text(cut.Find(".watch-order-next")));
        cut.FindAll(".watch-order-year-head")[0].Click();
        Assert.Equal(["Chicago Fire S01E01 · Pilot 10 Oct 2012 · 42 min", $"Chicago Fire S03E01 · Not Yet Airs 4 Mar {airs.Year} · 42 min"], Listed(cut));
        Assert.Equal(["Watched Chicago Fire S01E01"], cut.FindAll(".watch-order-row input").Select(i => i.GetAttribute("aria-label")));
    }

    [Fact]
    public void Episodes_without_an_air_date_are_counted_under_the_list()
    {
        var one = OpenOrder(InOrder(1, Pilot), signedIn: false);
        Assert.Equal("1 episode has no air date yet and aren't listed.", Text(one.FindAll("p.muted.small")[^1]));

        Service.Get(Order, InOrder(3, Pilot));
        var some = Open(Chicago, "?view=order");
        Assert.Equal("3 episodes have no air date yet and aren't listed.", Text(some.FindAll("p.muted.small")[^1]));

        Service.Get(Order, InOrder(0, Pilot));
        var none = Open(Chicago, "?view=order");
        Assert.DoesNotContain("no air date yet", none.Markup);
    }

    [Fact]
    public void Unticking_a_show_leaves_its_episodes_out_and_keeps_that_in_the_address()
    {
        var cut = OpenOrder(signedIn: false);
        var shows = cut.FindAll("[aria-label='Shows to include'] label");
        Assert.Equal(["Chicago Fire", "Chicago P.D."], shows.Select(Text));
        Assert.All(shows, s => Assert.True(s.QuerySelector("input")!.HasAttribute("checked")));

        shows[0].QuerySelector("input")!.Change(false);

        cut.WaitForAssertion(() => Assert.Equal(["2014"], YearNames(cut)));
        Assert.Equal($"?view=order&hide={Fire.Id}", Held);
        Assert.False(cut.FindAll("[aria-label='Shows to include'] input")[0].HasAttribute("checked"));

        cut.FindAll("[aria-label='Shows to include'] input")[0].Change(true);

        cut.WaitForAssertion(() => Assert.Equal(2, Years(cut).Count));
        Assert.Equal("?view=order", Held);
    }

    [Fact]
    public void An_address_that_leaves_shows_out_opens_without_them_and_with_them_all_out_says_there_is_nothing()
    {
        Seen(Fire, Pilot);
        Seen(Pd, Stepping);
        var cut = OpenOrder(hide: $"{Pd.Id},not-a-show");
        // P.D.'s episode is neither listed nor counted.
        Assert.StartsWith("1 of 3 aired episodes watched", Text(cut.Find(".watch-order-next")), StringComparison.Ordinal);
        Assert.Equal(["2012", "2014"], YearNames(cut));
        cut.FindAll(".watch-order-year-head")[1].Click();
        Assert.DoesNotContain(Listed(cut), r => r.StartsWith("Chicago P.D.", StringComparison.Ordinal));
        Assert.Equal(3, Listed(cut).Count);

        cut.FindAll("[aria-label='Shows to include'] input")[0].Change(false);

        cut.WaitForAssertion(() => Assert.Contains("No episodes with air dates for these shows.", cut.Markup));
        Assert.Empty(Years(cut));
    }

    [Fact]
    public void Up_to_here_leaves_alone_the_episodes_of_a_show_left_out()
    {
        var cut = OpenOrder(hide: $"{Pd.Id}");
        cut.FindAll(".watch-order-year-head")[1].Click();

        cut.FindAll(".watch-order-upto")[^1].Click();

        cut.WaitForAssertion(() => Assert.StartsWith("3 of 3 aired episodes watched", Text(cut.Find(".watch-order-next")), StringComparison.Ordinal));
        Assert.StartsWith($$"""{"episodeIds":["{{Pilot.Id}}","{{Mon.Id}}","{{Tonight.Id}}"],""", Assert.Single(Service.Sent(HttpMethod.Post, Watched)), StringComparison.Ordinal);
    }

    [Fact]
    public void Leaving_the_watch_order_for_another_view_drops_the_shows_left_out_from_the_address()
    {
        var cut = OpenOrder(signedIn: false, hide: $"{Pd.Id}");

        Tab(cut, "Links").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(Map(cut)));
        Assert.Equal("?view=map", Held);
    }

    [Fact]
    public void A_watch_order_that_cant_be_read_says_so_under_the_universe_and_trying_again_reads_it()
    {
        Service.Fails(HttpMethod.Get, Order);
        var cut = Open(Chicago, "?view=order");
        var alert = cut.WaitForElement("[role=alert]");
        Assert.Equal("One Chicago universe", cut.Find("h1").TextContent);
        Assert.Empty(Years(cut));

        Service.Get(Order, Episodes);
        alert.QuerySelector("button")!.Click();

        cut.WaitForAssertion(() => Assert.Equal(2, Years(cut).Count));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact(Skip = "BUG: a universe whose watch order the catalog doesn't have says \"Loading…\" for good")]
    public void A_universe_with_no_watch_order_doesnt_stay_loading()
    {
        Service.Get(Path, Chicago);
        Address.NavigateTo($"universes/{Fire.Id}?view=order");

        var cut = Render<UniversePage>(p => p.Add(x => x.Id, Fire.Id));

        cut.WaitForAssertion(() => Assert.Contains($"GET {Order}", Service.Calls));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
    }

    [Fact]
    public void When_the_members_place_cant_be_read_the_page_says_so_and_trying_again_finds_it()
    {
        Service.Fails(HttpMethod.Get, $"tracking/api/v1/progress/{Fire.Id}");
        var cut = OpenOrder();
        var alert = cut.WaitForElement("[role=alert]");
        Assert.Equal(2, Years(cut).Count);
        Assert.Empty(cut.FindAll(".watch-order-next"));

        Seen(Fire, Pilot);
        alert.QuerySelector("button")!.Click();

        cut.WaitForAssertion(() => Assert.StartsWith("1 of 4 aired episodes watched", Text(cut.Find(".watch-order-next")), StringComparison.Ordinal));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }
}
