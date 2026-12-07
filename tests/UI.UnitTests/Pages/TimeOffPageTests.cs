using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Fits your time off: finished shows a member can watch from start to end in the hours they have, one show or a
/// mix of two or three; the hours are held in the address.
/// </summary>
public class TimeOffPageTests : PageTests
{
    private const string Path = "analytics/api/v1/me/time-off";

    private static TimeOffShow Show(string title, int episodes = 10, int minutes = 600, double value = 8.2, string? landing = null, bool limited = false,
        params string[] reasons) => new(Guid.NewGuid(), title, null, episodes, minutes, value, landing, limited, reasons);

    private static TimeOff Of(IReadOnlyList<TimeOffShow> fits, TimeOffMix? mix = null, int hours = 20) => new(hours * 60, fits, mix);

    private static string Text(IElement element) => string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static List<string> Texts(IRenderedComponent<TimeOffPage> cut, string selector) => [.. cut.FindAll(selector).Select(Text)];

    private NavigationManager Address => Services.GetRequiredService<NavigationManager>();

    /// <summary>
    /// The page with <paramref name="query"/> in its address, opened by a member once the shows are in or have failed.
    /// </summary>
    private IRenderedComponent<TimeOffPage> Open(string query = "")
    {
        SignIn();
        Address.NavigateTo($"time-off{query}");
        var cut = Render<TimeOffPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Finding shows that fit…", cut.Markup));
        return cut;
    }

    /// <summary>
    /// The lengths of time offered, each with whether it is the one chosen.
    /// </summary>
    private static List<string> Chips(IRenderedComponent<TimeOffPage> cut) => [.. cut.FindAll("button.chip").Select(b => $"{b.TextContent}: {b.GetAttribute("aria-pressed")}")];

    [Fact]
    public void A_visitor_is_asked_to_sign_in_and_shown_no_shows()
    {
        Service.Get(Path, Of([Show("Chernobyl")]));

        var cut = Render<TimeOffPage>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in to find finished shows that fit your time off.", cut.Markup));
        Assert.DoesNotContain("Chernobyl", cut.Markup);
        Assert.Empty(cut.FindAll("button.chip"));
    }

    [Fact]
    public void With_no_hours_in_the_address_it_is_a_long_weekend_of_twenty()
    {
        Service.Get(Path, Of([Show("Chernobyl")]));

        var cut = Open();

        Assert.Equal(["hours=20"], Service.Queries(Path));
        Assert.Equal("How much time you have", cut.Find("[role=group]").GetAttribute("aria-label"));
        Assert.Equal(["A day: false", "A weekend: false", "A long weekend: true", "A week off: false"], Chips(cut));
        Assert.Equal("20", cut.Find("input[type=number]").GetAttribute("value"));
    }

    [Theory]
    [InlineData(6, "A day")]
    [InlineData(12, "A weekend")]
    [InlineData(40, "A week off")]
    public void Hours_in_the_address_that_are_one_of_the_lengths_offered_mark_it_chosen(int hours, string chosen)
    {
        Service.Get(Path, Of([Show("Chernobyl")], hours: hours));

        var cut = Open($"?hours={hours}");

        Assert.Equal([$"hours={hours}"], Service.Queries(Path));
        Assert.Equal([$"{chosen}: true"], Chips(cut).Where(c => c.EndsWith("true", StringComparison.Ordinal)));
    }

    [Fact]
    public void Hours_that_are_none_of_the_lengths_offered_mark_none_chosen()
    {
        Service.Get(Path, Of([Show("Chernobyl")], hours: 33));

        var cut = Open("?hours=33");

        Assert.Equal(["hours=33"], Service.Queries(Path));
        Assert.All(Chips(cut), c => Assert.EndsWith(": false", c, StringComparison.Ordinal));
        Assert.Equal("33", cut.Find("input[type=number]").GetAttribute("value"));
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(-5, 2)]
    [InlineData(500, 200)]
    public void Hours_out_of_range_are_brought_to_the_nearest_allowed(int asked, int used)
    {
        Service.Get(Path, Of([]));

        var cut = Open($"?hours={asked}");

        Assert.Equal([$"hours={used}"], Service.Queries(Path));
        Assert.Equal($"Nothing finished fits {used} hours that you haven't started. Try more time.", Text(cut.Find(".notice")));
    }

    [Fact]
    public void Choosing_a_length_puts_its_hours_in_the_address()
    {
        Service.Get(Path, Of([Show("Chernobyl")]));
        var cut = Open();

        cut.FindAll("button.chip").Single(b => b.TextContent == "A week off").Click();

        Assert.EndsWith("/time-off?hours=40", Address.Uri, StringComparison.Ordinal);
        cut.WaitForAssertion(() => Assert.Equal(["hours=20", "hours=40"], Service.Queries(Path)));
        Assert.Contains("A week off: true", Chips(cut));
    }

    [Theory]
    [InlineData("33", 33)]
    [InlineData("999", 200)]
    [InlineData("0", 2)]
    [InlineData("soon", 20)]
    public void Typing_hours_puts_them_in_the_address_within_range_and_what_isnt_a_number_keeps_the_hours_there_were(string typed, int hours)
    {
        Service.Get(Path, Of([Show("Chernobyl")]));
        var cut = Open();

        cut.Find("input[type=number]").Change(typed);

        Assert.EndsWith($"/time-off?hours={hours}", Address.Uri, StringComparison.Ordinal);
        cut.WaitForAssertion(() => Assert.Equal($"hours={hours}", Service.Queries(Path)[^1]));
        cut.WaitForAssertion(() => Assert.Equal($"{hours}", cut.Find("input[type=number]").GetAttribute("value")));
    }

    [Fact]
    public void Nothing_that_fits_says_so_with_the_hours_asked_for()
    {
        Service.Get(Path, Of([], hours: 6));

        var cut = Open("?hours=6");

        Assert.Equal("Nothing finished fits 6 hours that you haven't started. Try more time.", Text(cut.Find(".notice")));
        Assert.Empty(cut.FindAll("section"));
    }

    [Fact]
    public void A_show_that_fits_says_how_long_it_is_why_its_here_and_what_its_worth_and_links_to_itself()
    {
        var show = Show("Chernobyl", episodes: 5, minutes: 330, value: 9.34, landing: "sticks", limited: true, "Sticks the landing", "Rated 9.3");
        Service.Get(Path, Of([show, Show("Fleabag", episodes: 12, minutes: 318), Show("Threads", episodes: 1, minutes: 112)]));

        var cut = Open();

        Assert.Equal(["One show, start to finish"], Texts(cut, "section h2"));
        Assert.Equal(["5 episodes · 6 h · limited series", "12 episodes · 5 h", "1 episode · 1 h 52 min"], Texts(cut, ".backlog-body > .muted"));
        var row = cut.Find(".backlog-list > li");
        Assert.Equal(["Sticks the landing", "Rated 9.3"], row.QuerySelectorAll(".backlog-reasons li").Select(l => l.TextContent));
        Assert.Equal("9.3", row.QuerySelector(".rating-pill")!.TextContent);
        Assert.Equal("Worth your time, out of 10", row.QuerySelector(".rating-pill")!.GetAttribute("title"));
        Assert.All(row.QuerySelectorAll("a"), a => Assert.Equal($"shows/{show.ShowId}", a.GetAttribute("href")));
        Assert.Empty(cut.FindAll(".notice"));
    }

    [Fact]
    public void A_mix_that_fills_the_time_comes_first_with_how_much_of_it_the_shows_take()
    {
        Service.Get(Path, Of([Show("Chernobyl")], new TimeOffMix([Show("Fleabag", minutes: 318), Show("Watchmen", minutes: 540), Show("Devs", minutes: 400)], 1140)));

        var cut = Open();

        Assert.Equal(["A mix that fills it", "One show, start to finish"], Texts(cut, "section h2"));
        Assert.Equal("3 shows, 19 h of your 20 hours.", Text(cut.Find(".time-off-mix > p")));
        Assert.Equal(["Fleabag", "Watchmen", "Devs"], Texts(cut, ".time-off-mix a.strong"));
    }

    [Fact]
    public void A_mix_that_runs_past_the_time_says_its_a_little_over()
    {
        Service.Get(Path, Of([], new TimeOffMix([Show("Fleabag", minutes: 318), Show("Watchmen", minutes: 540)], 780), hours: 12));

        var cut = Open("?hours=12");

        Assert.Equal("2 shows, 13 h: a little over your 12 hours.", Text(cut.Find(".time-off-mix > p")));
        // A mix alone is something that fits: no word that nothing does, and no empty list of single shows.
        Assert.Equal(["A mix that fills it"], Texts(cut, "section h2"));
        Assert.Empty(cut.FindAll(".notice"));
    }

    [Fact]
    public void Shows_that_cant_be_found_say_so_and_trying_again_finds_them()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open("?hours=12");
        var alert = cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll("section, .notice"));
        // The time can still be changed.
        Assert.Equal(4, cut.FindAll("button.chip").Count);

        Service.Get(Path, Of([Show("Chernobyl")], hours: 12));
        alert.QuerySelector("button")!.Click();

        cut.WaitForElement(".backlog-list");
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Equal(["hours=12", "hours=12"], Service.Queries(Path));
    }

    [Fact(Skip = "BUG: with no answer from the service (a 404 the client reads as nothing) the page stays on \"Finding shows that fit…\" for good and says nothing")]
    public void Shows_the_service_has_no_answer_for_say_so_and_stop_the_looking()
    {
        // Nothing answers: the client reads the 404 as no answer at all.
        SignIn();
        var cut = Render<TimeOffPage>();
        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));

        cut.WaitForAssertion(() => Assert.DoesNotContain("Finding shows that fit…", cut.Markup));
        Assert.NotEmpty(cut.FindAll("[role=alert]"));
    }
}
