using Bunit;
using TvTracker;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// The Calendar view of My shows: when the episodes of the shows a member follows air, two weeks at a time in
/// their own time zone, day by day, with the weeks before and after a button away.
/// </summary>
public class CalendarViewTests : PageTests
{
    private const string Path = "tracking/api/v1/calendar";

    private static readonly Guid Severance = Guid.NewGuid(), Third = Guid.NewGuid();

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static DateTimeOffset At(DateOnly day, int hour, int minute = 0) => new(day.ToDateTime(new TimeOnly(hour, minute)), TimeSpan.Zero);

    private static CalendarItem Airing(DateTimeOffset? at, string title, bool watched = false, Guid? episode = null, int number = 3) =>
        new(Severance, "Severance", null, new EpisodeRef(episode ?? Guid.NewGuid(), Severance, 2, number, title, at, 50), watched);

    private static string Range(DateOnly start) => $"{start:d MMM} – {start.AddDays(13):d MMM yyyy}";

    /// <summary>
    /// The days a read of the calendar asked for, from its query.
    /// </summary>
    private (DateTimeOffset From, DateTimeOffset To) Asked(int read)
    {
        var query = System.Web.HttpUtility.ParseQueryString(Service.Queries(Path)[read]);
        return (DateTimeOffset.Parse(query["from"]!, System.Globalization.CultureInfo.InvariantCulture), DateTimeOffset.Parse(query["to"]!, System.Globalization.CultureInfo.InvariantCulture));
    }

    private IRenderedComponent<CalendarView> Open()
    {
        SignIn();
        var cut = Render<CalendarView>();
        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));
        return cut;
    }

    [Fact]
    public void It_opens_on_two_weeks_from_the_day_before_yesterday_and_asks_for_those_days()
    {
        var start = Today.AddDays(-2);

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains("No episodes of your shows air in these two weeks.", cut.Markup));
        Assert.Equal($"← Earlier {Range(start)} Later → Times in UTC", Text(cut.Find(".calendar-nav")));
        Assert.Equal((At(start, 0), At(start.AddDays(14), 0)), Asked(0));
        Assert.DoesNotContain("Loading…", cut.Markup);
    }

    [Fact]
    public void Episodes_are_listed_under_their_day_with_the_time_and_what_has_been_watched_marked()
    {
        var tomorrow = Today.AddDays(1);
        Service.Get(Path, new[] { Airing(At(Today, 20), "Who Is Alive?", watched: true, episode: Third), Airing(At(tomorrow, 9, 30), "Trojan's Horse", number: 4) });

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal(["Today", $"{tomorrow:dddd d MMMM}"], Texts(cut, ".calendar-day h2")));
        Assert.Equal(["20:00 Severance S02E03 · Who Is Alive? Watched", "09:30 Severance S02E04 · Trojan's Horse"], cut.FindAll(".calendar-day li").Select(Words));
        Assert.Equal([$"shows/{Severance}", $"episodes/{Third}"], cut.FindAll(".calendar-day li a").Take(2).Select(a => a.GetAttribute("href")));
        Assert.Equal(["calendar-day today", "calendar-day"], cut.FindAll(".calendar-day").Select(d => d.ClassName!.Trim()));
    }

    [Fact]
    public void Two_episodes_on_one_day_share_its_heading()
    {
        Service.Get(Path, new[] { Airing(At(Today, 20), "Who Is Alive?"), Airing(At(Today, 21), "Trojan's Horse", number: 4) });

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".calendar-day li").Count));
        Assert.Equal(["Today"], Texts(cut, ".calendar-day h2"));
    }

    [Fact]
    public void Under_the_spoiler_shield_an_episode_not_watched_yet_isnt_named()
    {
        FlagsOn.Add(FeatureFlags.SpoilerShield);
        Device.Preferences["spoiler-shield"] = "on";
        Service.Get(Path, new[] { Airing(At(Today, 20), "Who Is Alive?", watched: true), Airing(At(Today, 21), "Trojan's Horse", number: 4) });

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal(["20:00 Severance S02E03 · Who Is Alive? Watched", "21:00 Severance S02E04 Title hidden"], cut.FindAll(".calendar-day li").Select(Words)));
    }

    [Fact]
    public void An_episode_without_a_time_to_air_is_left_out()
    {
        Service.Get(Path, new[] { Airing(null, "Sometime") });

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains("No episodes of your shows air in these two weeks.", cut.Markup));
    }

    [Fact]
    public void Times_and_days_are_the_members_own()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");
        Service.Get("identity/api/v1/profile", new Profile("ann", "Ann", null, null, "America/Los_Angeles", "US", "en"));
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone);
        var today = DateOnly.FromDateTime(local.DateTime);
        // Three in the morning, tomorrow, in UTC: the evening before on the west coast.
        var airs = new DateTimeOffset(today.AddDays(1).ToDateTime(new TimeOnly(3, 0)), TimeSpan.Zero);
        Service.Get(Path, new[] { Airing(airs, "Who Is Alive?") });

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal(["Today"], Texts(cut, ".calendar-day h2")));
        Assert.Equal($"{TimeZoneInfo.ConvertTime(airs, zone):HH:mm}", Text(cut.Find(".calendar-day .time")));
        Assert.Contains("Times in America/Los_Angeles", Text(cut.Find(".calendar-nav")));
        // The days asked for start at the member's midnight.
        var start = today.AddDays(-2).ToDateTime(TimeOnly.MinValue);
        Assert.Equal(new DateTimeOffset(start, zone.GetUtcOffset(start)), Asked(0).From);
    }

    [Fact]
    public void Later_and_earlier_move_two_weeks_at_a_time_and_ask_for_those()
    {
        var start = Today.AddDays(-2);
        var cut = Open();
        cut.WaitForAssertion(() => Assert.Contains(Range(start), cut.Markup));
        Service.Get(Path, new[] { Airing(At(start.AddDays(15), 20), "Later On") });

        cut.FindAll(".calendar-nav button")[1].Click();

        cut.WaitForAssertion(() => Assert.Equal([$"{start.AddDays(15):dddd d MMMM}"], Texts(cut, ".calendar-day h2")));
        Assert.Contains(Range(start.AddDays(14)), Text(cut.Find(".calendar-nav")));
        Assert.Equal((At(start.AddDays(14), 0), At(start.AddDays(28), 0)), Asked(1));

        cut.FindAll(".calendar-nav button")[0].Click();
        cut.FindAll(".calendar-nav button")[0].Click();

        cut.WaitForAssertion(() => Assert.Equal(4, Service.Queries(Path).Count));
        Assert.Contains(Range(start.AddDays(-14)), Text(cut.Find(".calendar-nav")));
        Assert.Equal((At(start.AddDays(-14), 0), At(start, 0)), Asked(3));
    }

    [Fact]
    public void A_calendar_that_cant_be_read_says_so_instead_of_loading_for_ever_and_trying_again_shows_it()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        cut.WaitForAssertion(() => Assert.Equal(["Something went wrong on our side. Please try again."], Alerts(cut)));
        Assert.DoesNotContain("Loading…", cut.Markup);
        Service.Get(Path, new[] { Airing(At(Today, 20), "Who Is Alive?") });

        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Today"], Texts(cut, ".calendar-day h2")));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void Weeks_that_cant_be_read_dont_leave_the_earlier_weeks_episodes_under_their_dates()
    {
        var start = Today.AddDays(-2);
        Service.Get(Path, new[] { Airing(At(Today, 20), "Who Is Alive?") });
        var cut = Open();
        cut.WaitForElement(".calendar-day");
        Service.Fails(HttpMethod.Get, Path);

        cut.FindAll(".calendar-nav button")[1].Click();

        cut.WaitForAssertion(() => Assert.Equal(["Something went wrong on our side. Please try again."], Alerts(cut)));
        Assert.Contains(Range(start.AddDays(14)), Text(cut.Find(".calendar-nav")));
        Assert.Empty(cut.FindAll(".calendar-day"));
        Assert.DoesNotContain("Loading…", cut.Markup);

        // Trying again reads the weeks now shown.
        Service.Get(Path, Array.Empty<CalendarItem>());
        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Contains("No episodes of your shows air in these two weeks.", cut.Markup));
        Assert.Equal(At(start.AddDays(14), 0), Asked(2).From);
        Assert.Empty(Alerts(cut));
    }
}
