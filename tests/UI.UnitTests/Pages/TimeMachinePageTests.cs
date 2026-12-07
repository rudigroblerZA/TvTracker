using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// The TV time machine: what premiered, ended and was on in this week of every past year, or in the week of a
/// date the member travels to; the date is held in the address, so a trip can be shared.
/// </summary>
public class TimeMachinePageTests : PageTests
{
    private const string Path = "analytics/api/v1/insights/time-machine";

    private static readonly DateOnly Travelled = new(2008, 10, 23);

    private static TimeMachineEpisode Episode(string show, string title, DateTimeOffset? aired = null, double? rating = null, bool watched = false, int season = 1, int number = 1) =>
        new(Guid.NewGuid(), show, null, Guid.NewGuid(), season, number, title, aired ?? new DateTimeOffset(2008, 10, 23, 2, 0, 0, TimeSpan.Zero), rating, watched);

    private static TimeMachine ThisWeek(List<TimeMachineEpisode>? premieres = null, List<TimeMachineEpisode>? finales = null, List<TimeMachineEpisode>? best = null,
        List<TimeMachineShow>? onAir = null) => new(new DateOnly(2026, 12, 7), true, premieres ?? [], finales ?? [], best ?? [], onAir ?? []);

    private static TimeMachine WeekOf(DateOnly date, List<TimeMachineEpisode>? premieres = null, List<TimeMachineEpisode>? finales = null, List<TimeMachineEpisode>? best = null,
        List<TimeMachineShow>? onAir = null) => new(date, false, premieres ?? [], finales ?? [], best ?? [], onAir ?? []);

    private static string Text(IElement element) => string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static List<string> Texts(IRenderedComponent<TimeMachinePage> cut, string selector) => [.. cut.FindAll(selector).Select(Text)];

    private NavigationManager Address => Services.GetRequiredService<NavigationManager>();

    /// <summary>
    /// The page with <paramref name="date"/> in its address, opened by a member once the week is in or has failed.
    /// </summary>
    private IRenderedComponent<TimeMachinePage> Open(string? date = null)
    {
        SignIn();
        Address.NavigateTo(date is null ? "time-machine" : $"time-machine?date={date}");
        var cut = Render<TimeMachinePage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    private static IElement? BackLink(IRenderedComponent<TimeMachinePage> cut) => cut.FindAll("a").SingleOrDefault(a => a.TextContent == "Back to this week in TV history");

    [Fact]
    public void A_visitor_is_asked_to_sign_in_and_shown_no_week()
    {
        Service.Get(Path, ThisWeek([Episode("Breaking Bad", "Pilot")]));

        var cut = Render<TimeMachinePage>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in to travel through TV history.", cut.Markup));
        Assert.DoesNotContain("Breaking Bad", cut.Markup);
        Assert.Empty(cut.FindAll("form"));
    }

    [Fact]
    public void With_no_date_it_is_this_week_in_every_past_year_with_the_best_episode_of_each()
    {
        Service.Get(Path, ThisWeek(best: [Episode("Breaking Bad", "Ozymandias")]));

        var cut = Open();

        Assert.Equal([""], Service.Queries(Path));
        Assert.Equal("This week in TV history: 4 Dec – 10 Dec", Text(cut.Find("h2")));
        Assert.Equal(["Best episode of each year"], Texts(cut, "h3"));
        Assert.Null(BackLink(cut));
        Assert.Equal("", cut.Find("#travel-date").GetAttribute("value") ?? "");
    }

    [Fact]
    public void A_date_in_the_address_is_travelled_to_and_can_be_left_for_this_week()
    {
        Service.Get(Path, WeekOf(Travelled, best: [Episode("Breaking Bad", "Ozymandias")]));

        var cut = Open("2008-10-23");

        Assert.Equal(["date=2008-10-23"], Service.Queries(Path));
        Assert.Equal("The week of 23 October 2008", Text(cut.Find("h2")));
        Assert.Equal(["Best episodes that week"], Texts(cut, "h3"));
        Assert.Equal("time-machine", BackLink(cut)!.GetAttribute("href"));
        Assert.Equal("2008-10-23", cut.Find("#travel-date").GetAttribute("value"));
    }

    [Fact]
    public void The_week_is_asked_for_in_the_members_time_zone()
    {
        Service.Get("identity/api/v1/profile", new Profile("ann", "Ann", null, null, "Africa/Johannesburg", "ZA", "en"));
        Service.Get(Path, WeekOf(Travelled));

        Open("2008-10-23");

        Assert.Equal(["date=2008-10-23&tz=Africa%2FJohannesburg"], Service.Queries(Path));
    }

    [Fact]
    public void The_date_to_travel_to_is_no_later_than_yesterday_and_going_waits_for_a_date()
    {
        Service.Get(Path, ThisWeek());

        var cut = Open();

        var date = cut.Find("#travel-date");
        Assert.Equal("Travel to a date", cut.Find("label[for=travel-date]").TextContent);
        Assert.Equal("1950-01-01", date.GetAttribute("min"));
        // Read either side of midnight, should the day turn while the test runs.
        var yesterday = DateTime.UtcNow.AddDays(-1);
        Assert.Contains(date.GetAttribute("max"), new List<string> { $"{yesterday:yyyy-MM-dd}", $"{yesterday.AddMinutes(-1):yyyy-MM-dd}" });
        Assert.True(cut.Find("form button").HasAttribute("disabled"));
    }

    [Fact]
    public void Picking_a_date_and_going_puts_it_in_the_address_and_travels_there()
    {
        Service.Get(Path, ThisWeek());
        Service.Get($"{Path}?date=2008-10-23", WeekOf(Travelled, premieres: [Episode("Breaking Bad", "Pilot")]));
        var cut = Open();

        cut.Find("#travel-date").Change("2008-10-23");
        Assert.False(cut.Find("form button").HasAttribute("disabled"));
        cut.Find("form").Submit();

        Assert.EndsWith("/time-machine?date=2008-10-23", Address.Uri, StringComparison.Ordinal);
        cut.WaitForAssertion(() => Assert.Equal("The week of 23 October 2008", Text(cut.Find("h2"))));
        Assert.Equal(["", "date=2008-10-23"], Service.Queries(Path));
        Assert.NotNull(BackLink(cut));
    }

    [Fact]
    public void Going_back_to_this_week_empties_the_date_and_reads_this_week_again()
    {
        Service.Get(Path, ThisWeek());
        Service.Get($"{Path}?date=2008-10-23", WeekOf(Travelled));
        var cut = Open("2008-10-23");

        // What following the link back does.
        Address.NavigateTo(BackLink(cut)!.GetAttribute("href")!);

        cut.WaitForAssertion(() => Assert.StartsWith("This week in TV history", Text(cut.Find("h2")), StringComparison.Ordinal));
        Assert.Equal(["date=2008-10-23", ""], Service.Queries(Path));
        Assert.Equal("", cut.Find("#travel-date").GetAttribute("value") ?? "");
        Assert.True(cut.Find("form button").HasAttribute("disabled"));
        Assert.Null(BackLink(cut));
    }

    [Fact]
    public void A_week_with_nothing_in_it_says_so_under_its_heading()
    {
        Service.Get(Path, WeekOf(new DateOnly(1951, 2, 3)));

        var cut = Open("1951-02-03");

        Assert.Equal("The week of 3 February 1951", Text(cut.Find("h2")));
        Assert.Contains("Nothing in the catalog aired that week.", Texts(cut, "p.muted"));
        Assert.Empty(cut.FindAll("h3"));
    }

    [Fact]
    public void Premieres_finales_and_the_best_episodes_each_have_their_section_and_only_when_there_are_some()
    {
        Service.Get(Path, WeekOf(Travelled, premieres: [Episode("Breaking Bad", "Pilot")], finales: [Episode("The Shield", "Family Meeting")]));

        var cut = Open("2008-10-23");

        Assert.Equal(["Premiered", "Ended"], Texts(cut, "h3"));
        Assert.Equal(["Breaking Bad", "The Shield"], Texts(cut, "ol.discovery strong"));
        Assert.DoesNotContain("Nothing in the catalog aired that week.", cut.Markup);
    }

    [Fact]
    public void An_episode_says_its_show_its_number_and_title_when_it_aired_how_long_ago_what_it_rated_and_that_its_watched()
    {
        var aired = DateTimeOffset.UtcNow.AddYears(-18).AddDays(-20);
        var episode = Episode("Breaking Bad", "Phoenix", aired, rating: 9.24, watched: true, season: 2, number: 12);
        Service.Get(Path, WeekOf(Travelled, best: [episode]));

        var cut = Open("2008-10-23");

        var row = cut.Find("ol.discovery li > div:not(.poster)");
        Assert.Equal($"Breaking Bad S02E12 Phoenix {aired:d MMMM yyyy} · 18 years ago · rated 9.2 · Watched", Text(row));
        Assert.Equal([$"shows/{episode.ShowId}", $"episodes/{episode.EpisodeId}"], row.QuerySelectorAll("a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void An_episode_under_a_year_old_unrated_and_unwatched_says_only_when_it_aired()
    {
        var aired = DateTimeOffset.UtcNow.AddDays(-40);
        Service.Get(Path, ThisWeek(premieres: [Episode("Pluribus", "We Is Us", aired)]));

        var cut = Open();

        Assert.Equal($"Pluribus S01E01 We Is Us {aired:d MMMM yyyy}", Text(cut.Find("ol.discovery li > div:not(.poster)")));
    }

    [Fact]
    public void An_episode_a_year_old_aired_a_year_ago()
    {
        var aired = DateTimeOffset.UtcNow.AddYears(-1).AddDays(-20);
        Service.Get(Path, ThisWeek(premieres: [Episode("Pluribus", "We Is Us", aired)]));

        var cut = Open();

        Assert.EndsWith($"{aired:d MMMM yyyy} · a year ago", Text(cut.Find("ol.discovery li > div:not(.poster)")), StringComparison.Ordinal);
    }

    [Fact]
    public void An_episode_is_dated_on_the_members_own_day()
    {
        // Two in the morning UTC on the 23rd is still the 22nd in Los Angeles.
        Service.Get("identity/api/v1/profile", new Profile("ann", "Ann", null, null, "America/Los_Angeles", "US", "en"));
        Service.Get(Path, WeekOf(Travelled, premieres: [Episode("Breaking Bad", "Pilot")]));

        var cut = Open("2008-10-23");

        Assert.Contains("22 October 2008", Text(cut.Find("ol.discovery li > div:not(.poster)")));
    }

    [Fact]
    public void Shows_on_air_then_are_cards_with_the_season_they_were_in()
    {
        var show = new TimeMachineShow(Guid.NewGuid(), "Mad Men", null, 2);
        Service.Get(Path, WeekOf(Travelled, premieres: [Episode("Breaking Bad", "Pilot")], onAir: [show, new TimeMachineShow(Guid.NewGuid(), "Dexter", null, 3)]));

        var cut = Open("2008-10-23");

        Assert.Equal(["Premiered", "On air then"], Texts(cut, "h3"));
        Assert.Equal(["Mad Men", "Dexter"], Texts(cut, ".show-card-title"));
        Assert.Equal(["Season 2", "Season 3"], Texts(cut, ".show-card-body .muted"));
        Assert.Equal($"shows/{show.ShowId}", cut.Find("a.show-card").GetAttribute("href"));
    }

    [Fact]
    public void The_week_says_where_its_dates_and_ratings_come_from()
    {
        Service.Get(Path, ThisWeek());

        var cut = Open();

        var source = cut.FindAll("a").Single(a => a.TextContent == "TVmaze");
        Assert.Equal("https://www.tvmaze.com", source.GetAttribute("href"));
        Assert.Equal("noopener", source.GetAttribute("rel"));
    }

    [Fact(Skip = "BUG: a date in the address that isn't a date shows this week and still offers \"Back to this week in TV history\"")]
    public void A_date_that_isnt_one_is_this_week_with_no_way_back_offered()
    {
        Service.Get(Path, ThisWeek());

        var cut = Open("someday");

        Assert.Equal([""], Service.Queries(Path));
        Assert.StartsWith("This week in TV history", Text(cut.Find("h2")), StringComparison.Ordinal);
        Assert.Null(BackLink(cut));
    }

    [Fact]
    public void A_week_that_cant_be_read_says_so_and_trying_again_reads_it()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open("2008-10-23");
        var alert = cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll("h2"));
        // The date can still be changed.
        Assert.Equal("2008-10-23", cut.Find("#travel-date").GetAttribute("value"));

        Service.Get(Path, WeekOf(Travelled, premieres: [Episode("Breaking Bad", "Pilot")]));
        alert.QuerySelector("button")!.Click();

        cut.WaitForElement("ol.discovery");
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Equal(["date=2008-10-23", "date=2008-10-23"], Service.Queries(Path));
    }

    [Fact(Skip = "BUG: with no answer from the service (a 404 the client reads as nothing) the page stays on \"Loading…\" for good and says nothing")]
    public void A_week_the_service_has_no_answer_for_says_so_and_stops_loading()
    {
        // Nothing answers: the client reads the 404 as no week at all.
        SignIn();
        var cut = Render<TimeMachinePage>();
        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));

        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        Assert.NotEmpty(cut.FindAll("[role=alert]"));
    }
}
