using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Year in TV: a member's year added up, what they watched most, when, and what became of their shows; one year
/// at a time, the year in the address.
/// </summary>
public class YearInTvPageTests : PageTests
{
    private const string Path = "analytics/api/v1/me/year";

    private static readonly Guid Severance = Guid.NewGuid(), TheBear = Guid.NewGuid(), Lost = Guid.NewGuid();

    /// <summary>
    /// A year with viewing in it and none of the optional parts.
    /// </summary>
    private static readonly YearInTv Plain = new(2025, [2025], 84, 3720, 12, 5, 0, 40, 6, null, null, [], [], null, [], [], [], null, [], null);

    private static YearShow Show(Guid id, string title, int episodes = 10, int minutes = 450) => new(id, title, null, episodes, minutes);

    private static string Text(AngleSharp.Dom.IElement element) => string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static List<string> Texts(IRenderedComponent<YearInTvPage> cut, string selector) => [.. cut.FindAll(selector).Select(Text)];

    private IRenderedComponent<YearInTvPage> Open(string address = "year")
    {
        SignIn();
        Services.GetRequiredService<NavigationManager>().NavigateTo(address);
        var cut = Render<YearInTvPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Adding up your year…", cut.Markup));
        return cut;
    }

    [Fact]
    public void Signed_out_it_asks_to_sign_in()
    {
        var cut = Render<YearInTvPage>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in to see your year in TV.", cut.Markup));
        Assert.Empty(cut.FindAll(".stat-tiles"));
    }

    [Fact]
    public void The_year_is_added_up_in_hours_episodes_shows_and_days()
    {
        Service.Get(Path, Plain with { Bulk = 3 });

        var cut = Open();

        Assert.Equal("Your 2025 in TV", cut.Find("h1").TextContent);
        Assert.Equal(["62 h", "84", "12", "40"], Texts(cut, ".stat-value"));
        Assert.Equal(["watched", "episodes", "shows, 5 new to you", "days with TV · longest run 6 days"], Texts(cut, ".stat > .muted"));
        Assert.Contains("3 episodes marked many at once aren't counted, since when you watched them isn't known.", cut.Markup);
    }

    [Fact]
    public void One_of_anything_is_said_in_the_singular()
    {
        Service.Get(Path, Plain with { Episodes = 1, Minutes = 45, Shows = 1, NewShows = 1, DaysWatched = 1, LongestStreak = 1, Bulk = 1 });

        var cut = Open();

        Assert.Equal(["45 min", "1", "1", "1"], Texts(cut, ".stat-value"));
        Assert.Equal(["watched", "episode", "show, 1 new to you", "day with TV · longest run 1 day"], Texts(cut, ".stat > .muted"));
        Assert.Contains("1 episode marked many at once isn't counted, since when you watched it isn't known.", cut.Markup);
    }

    [Fact]
    public void The_most_watched_shows_are_listed_in_the_order_given_with_their_episodes_and_time()
    {
        Service.Get(Path, Plain with { TopShows = [Show(Severance, "Severance"), Show(TheBear, "The Bear", episodes: 1, minutes: 45)] });

        var cut = Open();

        Assert.Equal(["Severance", "The Bear"], Texts(cut, "ol.discovery li strong"));
        Assert.Equal(["10 episodes · 7 h 30 min", "1 episode · 45 min"], Texts(cut, "ol.discovery li > div > .small"));
        Assert.Equal([$"shows/{Severance}", $"shows/{TheBear}"], cut.FindAll("ol.discovery li div > a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void The_rhythm_names_the_busiest_month_the_biggest_day_the_network_and_the_genres()
    {
        Service.Get(Path, Plain with
        {
            BusiestMonth = new YearMonth(3, "March", 30, 1200),
            BusiestDay = new YearDay(new DateOnly(2025, 3, 14), 8, 360),
            TopNetwork = new YearShare("HBO", 1560, 0.42),
            Genres = [new YearShare("Drama", 2200, 0.59), new YearShare("Comedy", 1100, 0.3)]
        });

        var cut = Open();

        Assert.Equal(
            ["Busiest month: March, 20 h over 30 episodes", "Biggest day: 14 March, 8 episodes (6 h)", "Most of it on HBO: 42% of your time"],
            Texts(cut, "ul.plain-list li"));
        Assert.Equal(["Drama 59%", "Comedy 30%"], Texts(cut, "[aria-label='Time by genre'] li"));
    }

    [Fact]
    public void A_year_without_the_extras_shows_only_its_totals()
    {
        Service.Get(Path, Plain);

        var cut = Open();

        Assert.Equal(["Most watched", "Your rhythm"], Texts(cut, "h2"));
        Assert.Empty(cut.FindAll("ul.plain-list li"));
        Assert.Empty(cut.FindAll("[aria-label='Time by genre']"));
        Assert.DoesNotContain("marked many at once", cut.Markup);
        // One year only: no other year to go to.
        Assert.Empty(cut.FindAll("nav[aria-label=Years]"));
    }

    [Fact]
    public void A_shift_in_taste_is_compared_with_the_year_before()
    {
        Service.Get(Path, Plain with { Shift = [new YearShift("tone", "Tone", 0.4, 0.7, "Dark"), new YearShift("pace", "Pace", 0.6, 0.3, "Slow burn")] });

        var cut = Open();

        Assert.Contains("How your taste moved since 2024", Texts(cut, "h2"));
        Assert.Equal(["More \"dark\" · Tone", "More \"slow burn\" · Pace"], Texts(cut, "ul.plain-list li"));
    }

    [Fact]
    public void The_highlights_are_the_best_episode_watched_and_the_show_followed_ahead_of_the_rest()
    {
        Service.Get(Path, Plain with
        {
            BestEpisode = new YearEpisode(Severance, "Severance", null, 2, 7, "Chikhai Bardo", 9.6),
            CalledIt = new YearCalledIt(TheBear, "The Bear", null, new DateTime(2025, 2, 3, 0, 0, 0, DateTimeKind.Utc), 0.91, 120, 8.4)
        });

        var cut = Open();

        Assert.Contains("Highlights", Texts(cut, "h2"));
        Assert.Equal(
            ["Best rated episode you watched: Severance S02E07 \"Chikhai Bardo\" · rated 9.6",
                "You called it: The Bear · followed 3 February, before 91% of its 120 followers here"],
            Texts(cut, "ul.plain-list li"));
        Assert.Equal([$"shows/{Severance}", $"shows/{TheBear}"], cut.FindAll("ul.plain-list li a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void With_only_a_show_called_early_the_highlights_have_just_that()
    {
        Service.Get(Path, Plain with { CalledIt = new YearCalledIt(TheBear, "The Bear", null, new DateTime(2025, 2, 3, 0, 0, 0, DateTimeKind.Utc), 0.5, 40, null) });

        var cut = Open();

        Assert.Equal(["You called it: The Bear · followed 3 February, before 50% of its 40 followers here"], Texts(cut, "ul.plain-list li"));
    }

    [Fact]
    public void Shows_finished_caught_up_on_and_left_behind_each_get_a_list_only_when_there_are_some()
    {
        Service.Get(Path, Plain with { Finished = [Show(Lost, "Lost")], LeftBehind = [Show(Severance, "Severance"), Show(TheBear, "The Bear")] });

        var cut = Open();

        Assert.Equal(["Most watched", "Your rhythm", "Finished", "Left behind"], Texts(cut, "h2"));
        var chips = cut.FindAll("section a.chip");
        Assert.Equal(["Lost", "Severance", "The Bear"], chips.Select(c => c.TextContent));
        Assert.Equal([$"shows/{Lost}", $"shows/{Severance}", $"shows/{TheBear}"], chips.Select(c => c.GetAttribute("href")));
        Assert.Contains("Ended shows you saw the last of.", cut.Markup);
        Assert.DoesNotContain("Still running, and you're up to date.", cut.Markup);
    }

    [Fact]
    public void A_year_with_nothing_watched_says_so_instead_of_totals()
    {
        Service.Get(Path, Plain with { Episodes = 0, Minutes = 0, Shows = 0, NewShows = 0, DaysWatched = 0, LongestStreak = 0 });

        var cut = Open();

        Assert.Contains("Nothing watched in 2025 yet.", cut.Markup);
        Assert.Empty(cut.FindAll(".stat-tiles"));
        Assert.Empty(cut.FindAll("h2"));
    }

    [Fact]
    public void Other_years_with_viewing_are_linked_and_going_to_one_asks_for_that_year()
    {
        Service.Get(Path, Plain with { Years = [2025, 2024, 2023] });
        Service.Get(Path + "?year=2024", Plain with { Year = 2024, Years = [2025, 2024, 2023], Episodes = 7 });
        var cut = Open();
        // No year in the address: the service picks the latest with viewing.
        Assert.Equal([""], Service.Queries(Path));
        var years = cut.FindAll("nav[aria-label=Years] a");
        Assert.Equal(["year?year=2025", "year?year=2024", "year?year=2023"], years.Select(y => y.GetAttribute("href")));
        Assert.Equal("2025", Assert.Single(years, y => y.GetAttribute("aria-current") == "page").TextContent);

        Services.GetRequiredService<NavigationManager>().NavigateTo("year?year=2024");

        cut.WaitForAssertion(() => Assert.Equal("Your 2024 in TV", cut.Find("h1").TextContent));
        Assert.Equal(["", "year=2024"], Service.Queries(Path));
        Assert.Equal("2024", cut.Find("nav[aria-label=Years] a[aria-current=page]").TextContent);
        Assert.Equal("7", Texts(cut, ".stat-value")[1]);
    }

    [Fact]
    public void A_year_in_the_address_is_asked_for_in_the_members_time_zone()
    {
        Service.Get("identity/api/v1/profile", new Profile("ann", "Ann", null, null, "Africa/Johannesburg", "ZA", "en"));
        Service.Get(Path, Plain with { Year = 2023 });

        Open("year?year=2023");

        Assert.Equal(["year=2023&tz=Africa%2FJohannesburg"], Service.Queries(Path));
    }

    [Fact]
    public void A_year_that_cant_be_read_says_so_and_can_be_tried_again()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll(".stat-tiles"));

        Service.Get(Path, Plain);
        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Equal("Your 2025 in TV", cut.Find("h1").TextContent));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_year_the_service_has_no_answer_for_says_so_and_stops_waiting()
    {
        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains("Your year in TV isn't available right now.", cut.Find("[role=alert]").TextContent));
        Assert.DoesNotContain("Adding up your year…", cut.Markup);
    }
}
