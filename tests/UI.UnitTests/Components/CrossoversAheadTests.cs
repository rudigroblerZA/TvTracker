using System.Text.Json;
using Bunit;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// Crossovers coming up across the shows a member follows, on Up Next: when each starts, its episodes show by
/// show, how far behind the member is in each, and what to catch up on first. Up Next shows its own errors, so
/// this section stays away when there is nothing ahead or anything it reads fails.
/// </summary>
public class CrossoversAheadTests : PageTests
{
    private const string Follows = "tracking/api/v1/follows";
    private const string Crossovers = "catalog/api/v1/crossovers";

    private static readonly Guid Fire = Guid.NewGuid(), Med = Guid.NewGuid(), PD = Guid.NewGuid(), Universe = Guid.NewGuid();

    private static readonly DateTimeOffset Today = new(DateTime.UtcNow.Date, TimeSpan.Zero);

    private static string Progress(Guid show) => $"tracking/api/v1/progress/{show}";

    private static Follow Following(Guid show) => new(show, null, null, null, WatchStatus.Watching, 0, 0, DateTime.UtcNow);

    private static ShowProgress Watched(Guid show, int watched, int aired) => new(show, WatchStatus.Watching, aired, aired, watched, 0, null, [], []);

    private static CrossoverPart Part(Guid show, string title, int episode, DateTimeOffset airs) => new(show, title, null, Guid.NewGuid(), 12, episode, "Part", airs);

    private static Crossover Event(DateTimeOffset starts, params CrossoverPart[] parts) => new(Guid.NewGuid(), "Infection", Universe, "One Chicago", starts, parts);

    private static Crossover ThreeParts(int inDays = 1)
    {
        var starts = Today.AddDays(inDays).AddHours(20);
        return Event(starts, Part(Fire, "Chicago Fire", 4, starts), Part(Med, "Chicago Med", 4, starts.AddHours(1)), Part(PD, "Chicago P.D.", 4, starts.AddHours(2)));
    }

    private IRenderedComponent<CrossoversAhead> Open(params Crossover[] crossovers)
    {
        SignIn();
        Service.On(HttpMethod.Post, Crossovers, _ => Service.Json(crossovers));
        var cut = Render<CrossoversAhead>();
        cut.WaitForAssertion(() => Assert.Contains($"GET {Follows}", Service.Calls));
        return cut;
    }

    [Fact]
    public void A_member_who_follows_nothing_has_no_crossovers_asked_for()
    {
        var cut = Open(ThreeParts());

        Assert.Empty(cut.Markup.Trim());
        Assert.DoesNotContain($"POST {Crossovers}", Service.Calls);
    }

    [Fact]
    public void With_no_crossover_ahead_for_the_shows_followed_the_section_is_left_out()
    {
        Service.Get(Follows, new[] { Following(Fire), Following(Med) });

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains($"POST {Crossovers}", Service.Calls));
        Assert.Empty(cut.Markup.Trim());
        using var sent = JsonDocument.Parse(Assert.Single(Service.Sent(HttpMethod.Post, Crossovers)));
        Assert.Equal(new[] { Fire, Med }.Order(), sent.RootElement.GetProperty("showIds").EnumerateArray().Select(id => id.GetGuid()).Order());
    }

    [Fact]
    public void A_crossover_names_its_universe_and_its_episodes_with_how_far_behind_the_member_is_in_each_show()
    {
        Service.Get(Follows, new[] { Following(Fire), Following(Med) });
        Service.Get(Progress(Fire), Watched(Fire, 40, 40));
        Service.Get(Progress(Med), Watched(Med, 37, 40));
        var crossover = ThreeParts();

        var cut = Open(crossover);

        cut.WaitForAssertion(() => Assert.Equal("Crossover ahead", cut.Find("h2").TextContent));
        Assert.Equal("Infection", cut.Find(".up-next-body > a.strong").TextContent);
        Assert.Equal("One Chicago · starts tomorrow", Text(cut.Find(".up-next-body > .muted")));
        var airs = crossover.StartsAtUtc;
        Assert.Equal(
        [
            $"Chicago Fire S12E04 · {airs:ddd d MMM} caught up",
            $"Chicago Med S12E04 · {airs:ddd d MMM} 3 to catch up",
            $"Chicago P.D. S12E04 · {airs:ddd d MMM} not following"
        ], Texts(cut, ".crossover-parts li"));
        Assert.Equal(["tag tone-good", "tag tone-warn", "tag"], cut.FindAll(".crossover-parts .tag").Select(t => t.ClassName!.Trim()));
        Assert.Equal([$"universes/{Universe}", $"universes/{Universe}", $"shows/{Fire}", $"shows/{Med}", $"shows/{PD}", $"universes/{Universe}"],
            cut.FindAll("section a").Select(a => a.GetAttribute("href")));
        // Only the shows followed are asked about.
        Assert.DoesNotContain($"GET {Progress(PD)}", Service.Calls);
    }

    [Theory]
    [InlineData(3, "3 episodes to catch up on first: see the watch order")]
    [InlineData(1, "1 episode to catch up on first: see the watch order")]
    public void What_stands_between_the_member_and_the_crossover_is_counted_with_a_link_to_the_watch_order(int behind, string link)
    {
        Service.Get(Follows, new[] { Following(Fire), Following(Med) });
        Service.Get(Progress(Fire), Watched(Fire, 40, 40));
        Service.Get(Progress(Med), Watched(Med, 40 - behind, 40));

        var cut = Open(ThreeParts());

        cut.WaitForAssertion(() => Assert.Equal(link, Text(cut.Find(".up-next-body > a.small"))));
    }

    [Fact]
    public void A_show_not_started_says_so_and_isnt_counted_as_catching_up()
    {
        Service.Get(Follows, new[] { Following(Fire), Following(Med) });
        Service.Get(Progress(Fire), Watched(Fire, 40, 40));
        Service.Get(Progress(Med), Watched(Med, 0, 40));

        var cut = Open(ThreeParts());

        cut.WaitForAssertion(() => Assert.Equal("not started (40 aired)", Text(cut.FindAll(".crossover-parts .tag")[1])));
        Assert.Empty(cut.FindAll(".up-next-body > a.small"));
    }

    [Fact]
    public void When_it_starts_is_today_tomorrow_a_weekday_this_week_or_a_date()
    {
        Service.Get(Follows, new[] { Following(Fire) });
        Crossover[] crossovers = [ThreeParts(0), ThreeParts(1), ThreeParts(3), ThreeParts(10)];

        var cut = Open(crossovers);

        cut.WaitForAssertion(() => Assert.Equal(
        [
            "One Chicago · starts today",
            "One Chicago · starts tomorrow",
            $"One Chicago · starts {crossovers[2].StartsAtUtc:dddd}",
            $"One Chicago · starts {crossovers[3].StartsAtUtc:ddd d MMM}"
        ], Texts(cut, ".up-next-body > .muted")));
    }

    [Fact]
    public void Follows_that_cant_be_read_leave_the_section_out_without_an_error()
    {
        Service.Fails(HttpMethod.Get, Follows);

        var cut = Open(ThreeParts());

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void Crossovers_that_cant_be_read_leave_the_section_out_without_an_error()
    {
        Service.Get(Follows, new[] { Following(Fire) });
        SignIn();
        Service.Fails(HttpMethod.Post, Crossovers);

        var cut = Render<CrossoversAhead>();

        cut.WaitForAssertion(() => Assert.Contains($"POST {Crossovers}", Service.Calls));
        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void Progress_that_cant_be_read_leaves_the_section_out_without_an_error()
    {
        Service.Get(Follows, new[] { Following(Fire) });
        Service.Fails(HttpMethod.Get, Progress(Fire));

        var cut = Open(ThreeParts());

        cut.WaitForAssertion(() => Assert.Contains($"GET {Progress(Fire)}", Service.Calls));
        Assert.Empty(cut.Markup.Trim());
    }
}
