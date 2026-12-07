using System.Text.Json;
using System.Text.RegularExpressions;
using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Holiday episodes: the best known episodes made for a holiday, and for a member the ones from the shows they
/// follow, each placed against how far they have watched.
/// </summary>
public partial class HolidaysPageTests : PageTests
{
    private const string List = "catalog/api/v1/holidays", Christmas = "catalog/api/v1/holidays/christmas", Halloween = "catalog/api/v1/holidays/halloween";

    private const string MineAtChristmas = "catalog/api/v1/holidays/christmas/shows", Follows = "tracking/api/v1/follows";

    private static readonly Guid Office = Guid.NewGuid(), Community = Guid.NewGuid(), Lost = Guid.NewGuid(), Frasier = Guid.NewGuid(), MadMen = Guid.NewGuid();

    private static readonly List<HolidaySummary> Both = [new("christmas", "Christmas", new DateOnly(2026, 12, 25), 18), new("halloween", "Halloween", new DateOnly(2027, 10, 31), 328)];

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private static string Text(AngleSharp.Dom.IElement element) => Spaces().Replace(element.TextContent, " ").Trim();

    private static Holiday Day(string name, int daysAway = 18, IReadOnlyList<HolidayEpisode>? episodes = null, IReadOnlyList<HolidayShow>? shows = null) =>
        new(name.ToLowerInvariant(), name, name == "Christmas" ? new DateOnly(2026, 12, 25) : new DateOnly(2027, 10, 31), daysAway, episodes ?? [], shows ?? []);

    private static HolidayEpisode Episode(Guid show, string showTitle, int season, int number, string title, bool standsAlone = false) =>
        new(show, showTitle, null, Guid.NewGuid(), season, number, title, null, null, null, true, standsAlone);

    private static Follow Following(Guid show) => new(show, null, null, ShowStatus.Airing, WatchStatus.Watching, 0, 0, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

    /// <summary>
    /// A member's progress in a show: the episodes watched, and the one that is next (none when caught up).
    /// </summary>
    private void Watched(Guid show, (int Season, int Number)? next, params Guid[] watched) =>
        Service.Get($"tracking/api/v1/progress/{show}", new ShowProgress(show, WatchStatus.Watching, 50, 50, watched.Length, 0,
            next is { } n ? new EpisodeRef(Guid.NewGuid(), show, n.Season, n.Number, "Next", null, null) : null, [], watched));

    private IRenderedComponent<HolidaysPage> Open(string? key = null)
    {
        var cut = Render<HolidaysPage>(p => p.Add(h => h.Key, key));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    private static List<string> Sections(IRenderedComponent<HolidaysPage> cut) => [.. cut.FindAll("section h2").Select(h => h.TextContent)];

    [Fact]
    public void Opened_without_a_holiday_it_shows_the_first_of_the_list()
    {
        Service.Get(List, Both);
        Service.Get(Christmas, Day("Christmas"));

        var cut = Open();

        Assert.Equal("Friday 25 December · in 18 days", cut.Find("h1 ~ p.muted").TextContent);
        var chips = cut.FindAll(".chips a");
        Assert.Equal(["Christmas", "Halloween"], chips.Select(c => c.TextContent));
        Assert.Equal(["holidays/christmas", "holidays/halloween"], chips.Select(c => c.GetAttribute("href")));
        Assert.Equal(["page", null], chips.Select(c => c.GetAttribute("aria-current")));
        Assert.DoesNotContain($"GET {Halloween}", Service.Calls);
    }

    [Fact]
    public void A_holiday_asked_for_by_name_is_the_one_shown_and_another_is_read_when_the_page_moves_to_it()
    {
        Service.Get(List, Both);
        Service.Get(Christmas, Day("Christmas", episodes: [Episode(Office, "The Office", 2, 10, "Christmas Party")]));
        Service.Get(Halloween, Day("Halloween", daysAway: 328, episodes: [Episode(Community, "Community", 2, 6, "Epidemiology")]));

        var cut = Open("halloween");

        Assert.Equal("Sunday 31 October · in 328 days", cut.Find("h1 ~ p.muted").TextContent);
        Assert.Equal("Halloween", cut.Find(".chips [aria-current=page]").TextContent);
        Assert.Contains("Epidemiology", cut.Markup);
        Assert.DoesNotContain($"GET {Christmas}", Service.Calls);

        cut.Render(p => p.Add(h => h.Key, "christmas"));

        cut.WaitForAssertion(() => Assert.Contains("Christmas Party", cut.Markup));
        Assert.Equal("Christmas", cut.Find(".chips [aria-current=page]").TextContent);
        Assert.DoesNotContain("Epidemiology", cut.Markup);
        // The list of holidays is the same whichever is open: it is read once.
        Assert.Single(Service.Calls, c => c == $"GET {List}");
    }

    [Fact]
    public void With_no_list_of_holidays_it_opens_on_halloween_without_the_chips()
    {
        Service.Get(Halloween, Day("Halloween"));

        var cut = Open();

        Assert.Contains("Sunday 31 October", cut.Markup);
        Assert.Empty(cut.FindAll(".chips"));
    }

    [Theory]
    [InlineData(0, "today")]
    [InlineData(1, "tomorrow")]
    [InlineData(2, "in 2 days")]
    public void The_day_says_how_far_off_it_is(int daysAway, string expected)
    {
        Service.Get(Christmas, Day("Christmas", daysAway));

        var cut = Open("christmas");

        Assert.Equal($"Friday 25 December · {expected}", cut.Find("h1 ~ p.muted").TextContent);
    }

    [Fact]
    public void A_best_known_episode_names_its_show_and_gives_what_is_known_of_it()
    {
        var party = Episode(Office, "The Office", 2, 10, "Christmas Party", standsAlone: true) with
        {
            AirsAtUtc = new DateTimeOffset(2005, 12, 6, 2, 0, 0, TimeSpan.Zero),
            RuntimeMinutes = 22,
            Rating = 8.96
        };
        var constant = Episode(Lost, "Lost", 4, 5, "The Constant") with { RuntimeMinutes = 65 };
        var bare = Episode(MadMen, "Mad Men", 4, 2, "Christmas Comes But Once a Year");
        Service.Get(Christmas, Day("Christmas", episodes: [party, constant, bare]));

        var cut = Open("christmas");

        Assert.Equal(["Best known"], Sections(cut));
        var rows = cut.FindAll("section li");
        Assert.Equal(["The Office", "Lost", "Mad Men"], rows.Select(r => r.QuerySelector("strong")!.TextContent));
        Assert.Equal(["S02E10 Christmas Party", "S04E05 The Constant", "S04E02 Christmas Comes But Once a Year"], rows.Select(r => Text(r.QuerySelector("div > div")!)));
        Assert.Equal(["Stands alone, usually 2005 · 22 min · rated 9.0", "1 h 5 min", ""], rows.Select(r => Text(r.QuerySelector(".muted.small")!)));
        Assert.Equal([$"shows/{Office}", $"episodes/{party.EpisodeId}"], rows[0].QuerySelectorAll("a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void Shows_made_for_the_season_are_shown_eight_at_most()
    {
        var shows = Enumerable.Range(1, 10).Select(i => new HolidayShow(Guid.NewGuid(), $"Dash and Lily {i}", null)).ToList();
        Service.Get(Christmas, Day("Christmas", shows: shows));

        var cut = Open("christmas");

        Assert.Equal(["Made for the season"], Sections(cut));
        Assert.Equal(shows.Take(8).Select(s => $"shows/{s.ShowId}"), cut.FindAll("section a.show-card").Select(a => a.GetAttribute("href")));
        Assert.Equal("Dash and Lily 1", cut.Find(".show-card-title").TextContent);
    }

    [Fact]
    public void A_visitor_sees_the_best_known_only_and_is_asked_nothing_of_their_own()
    {
        Service.Get(Christmas, Day("Christmas", episodes: [Episode(Office, "The Office", 2, 10, "Christmas Party")]));

        var cut = Open("christmas");

        Assert.Equal(["Best known"], Sections(cut));
        Assert.DoesNotContain($"GET {Follows}", Service.Calls);
        Assert.DoesNotContain($"POST {MineAtChristmas}", Service.Calls);
    }

    [Fact]
    public void A_members_own_episodes_come_first_what_can_be_watched_now_and_say_where_each_sits()
    {
        SignIn();
        var party = Episode(Office, "The Office", 2, 10, "Christmas Party");
        var seen = Episode(Office, "The Office", 1, 3, "Secret Santa");
        var skipped = Episode(Office, "The Office", 2, 4, "A Benihana Christmas");
        var later = Episode(Office, "The Office", 3, 1, "Moroccan Christmas");
        var claymation = Episode(Community, "Community", 2, 11, "Abed's Uncontrollable Christmas", standsAlone: true);
        var constant = Episode(Lost, "Lost", 4, 5, "The Constant");
        var grinch = Episode(Frasier, "Frasier", 3, 9, "Frasier Grinch", standsAlone: true);
        var others = Episode(MadMen, "Mad Men", 4, 2, "Christmas Comes But Once a Year");
        Service.Get(Follows, new List<Follow> { Following(Office), Following(Community), Following(Lost), Following(Frasier) });
        Service.Get(Christmas, Day("Christmas", episodes: [party, others, constant]));
        Service.On(HttpMethod.Post, MineAtChristmas, _ => Service.Json(Day("Christmas", episodes: [seen, later, constant, grinch, party, claymation, skipped])));
        // The Office is up to S02E10; Community has no progress at all; Lost is followed with nothing watched; Frasier
        // is caught up, with nothing next.
        Watched(Office, (2, 10), seen.EpisodeId);
        Service.Get($"tracking/api/v1/progress/{Lost}", new ShowProgress(Lost, WatchStatus.PlanToWatch, 100, 100, 0, 0, null, [], []));
        Watched(Frasier, null, Guid.NewGuid());

        var cut = Open("christmas");

        using var sent = JsonDocument.Parse(Assert.Single(Service.Sent(HttpMethod.Post, MineAtChristmas)));
        var followed = new List<Guid> { Office, Community, Lost, Frasier };
        Assert.Equal(followed.Order(), sent.RootElement.GetProperty("showIds").EnumerateArray().Select(i => i.GetGuid()).Order());
        Assert.Equal(["From your shows", "Best known"], Sections(cut));
        var mine = cut.FindAll("section")[0].QuerySelectorAll("li");
        Assert.Equal(
            ["S02E10 Christmas Party: Up next for you",
             "S02E04 A Benihana Christmas: Skipped: behind where you are",
             "S02E11 Abed's Uncontrollable Christmas: Not started · stands alone, usually",
             "S03E09 Frasier Grinch: Ahead of you · stands alone, usually",
             "S04E05 The Constant: Not started",
             "S03E01 Moroccan Christmas: Ahead of you in the story",
             "S01E03 Secret Santa: Watched"],
            mine.Select(m => $"{Text(m.QuerySelector("div > div")!)}: {m.QuerySelector(".tag")!.TextContent}"));
        // Their own shows are above, so the best known are only the rest.
        Assert.Equal(["Mad Men"], cut.FindAll("section")[1].QuerySelectorAll("strong").Select(s => s.TextContent));
    }

    [Fact]
    public void A_member_whose_shows_have_no_episode_for_the_day_is_told_so_and_shown_the_best_known()
    {
        SignIn();
        Service.Get(Follows, new List<Follow> { Following(Lost) });
        Service.Get(Christmas, Day("Christmas", episodes: [Episode(Office, "The Office", 2, 10, "Christmas Party")]));
        Service.On(HttpMethod.Post, MineAtChristmas, _ => Service.Json(Day("Christmas")));

        var cut = Open("christmas");

        Assert.Contains("None of the shows you follow has one. Here are the best known.", cut.FindAll("section")[0].TextContent);
        Assert.Equal("The Office", cut.FindAll("section")[1].QuerySelector("strong")!.TextContent);
    }

    [Fact]
    public void A_member_who_follows_nothing_is_told_the_same_without_the_catalog_being_asked()
    {
        SignIn();
        Service.Get(Follows, new List<Follow>());
        Service.Get(Christmas, Day("Christmas", episodes: [Episode(Office, "The Office", 2, 10, "Christmas Party")]));

        var cut = Open("christmas");

        Assert.Contains("None of the shows you follow has one.", cut.FindAll("section")[0].TextContent);
        Assert.DoesNotContain($"POST {MineAtChristmas}", Service.Calls);
    }

    [Fact]
    public void Behind_the_spoiler_shield_a_members_unwatched_titles_are_hidden_until_picked()
    {
        SignIn();
        FlagsOn.Add("spoiler-shield");
        Device.Preferences["spoiler-shield"] = "on";
        var seen = Episode(Office, "The Office", 1, 3, "Secret Santa");
        var party = Episode(Office, "The Office", 2, 10, "Christmas Party");
        Service.Get(Follows, new List<Follow> { Following(Office) });
        Service.Get(Christmas, Day("Christmas"));
        Service.On(HttpMethod.Post, MineAtChristmas, _ => Service.Json(Day("Christmas", episodes: [seen, party])));
        Watched(Office, (2, 10), seen.EpisodeId);

        var cut = Open("christmas");

        var hidden = cut.WaitForElement(".spoiler-hidden");
        Assert.Equal("Title hidden", hidden.TextContent);
        Assert.DoesNotContain("Christmas Party", cut.Markup);
        Assert.Contains("Secret Santa", cut.Markup);

        hidden.Click();

        Assert.Equal($"episodes/{party.EpisodeId}", cut.FindAll("section a").Single(a => a.TextContent == "Christmas Party").GetAttribute("href"));
        Assert.Empty(cut.FindAll(".spoiler-hidden"));
    }

    [Fact]
    public void A_holiday_that_cant_be_read_says_so_and_can_be_asked_for_again()
    {
        Service.Get(List, Both);
        Service.Fails(HttpMethod.Get, Christmas);
        var cut = Open();
        cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll("section"));
        // The holidays that were read are still there to pick another from.
        Assert.Equal(2, cut.FindAll(".chips a").Count);

        Service.Get(Christmas, Day("Christmas", episodes: [Episode(Office, "The Office", 2, 10, "Christmas Party")]));
        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Best known"], Sections(cut)));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_holiday_that_isnt_one_says_so_and_stops_waiting()
    {
        Service.Get(List, Both);

        var cut = Open("pancake-day");

        cut.WaitForAssertion(() => Assert.Contains("There's no holiday by that name here.", cut.Markup));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void When_a_members_shows_cant_be_checked_their_section_says_so_beside_the_error()
    {
        SignIn();
        Service.Get(List, Both);
        Service.Get(Christmas, Day("Christmas"));
        Service.Fails(HttpMethod.Get, Follows);

        var cut = Render<HolidaysPage>(p => p.Add(h => h.Key, "christmas"));

        cut.WaitForElement("[role=alert]");
        cut.WaitForAssertion(() => Assert.Contains("Your shows couldn't be checked.", cut.Markup));
        Assert.DoesNotContain("Loading…", cut.Markup);
    }
}
