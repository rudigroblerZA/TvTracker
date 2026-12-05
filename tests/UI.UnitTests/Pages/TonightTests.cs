using System.Net;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Tonight: a plan for the evening from what the member is watching, made for the time and mood in the address,
/// changed by swapping a show out, and marked watched in one go.
/// </summary>
public class TonightTests : PageTests
{
    private const string Queue = "tracking/api/v1/tonight/queue";
    private const string WatchedPath = "tracking/api/v1/watched";

    private static readonly Guid Sitcom = Guid.NewGuid(), Drama = Guid.NewGuid();

    private static TonightShow Show(Guid id, string title, int episodes, int minutes) =>
        new(id, title, null, [], WatchStatus.Watching, DateTime.UtcNow.AddDays(-3), 0,
            [.. Enumerable.Range(1, episodes).Select(i => new TonightEpisode(Guid.NewGuid(), 1, i, $"Episode {i}", minutes, false))]);

    private NavigationManager Address => Services.GetRequiredService<NavigationManager>();

    private IRenderedComponent<Tonight> Open(string address = "tonight")
    {
        SignIn();
        Address.NavigateTo(address);
        var cut = Render<Tonight>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Planning…", cut.Markup));
        return cut;
    }

    private static string[] Planned(IRenderedComponent<Tonight> cut) => [.. cut.FindAll("ol.tonight-plan > li a.strong").Select(a => a.TextContent)];

    [Fact]
    public void With_nothing_followed_there_is_nothing_to_plan_from_and_the_page_says_where_to_look()
    {
        var cut = Open();

        Assert.Contains("Nothing to plan from yet", cut.Markup);
        Assert.Empty(cut.FindAll("ol.tonight-plan"));
    }

    [Fact]
    public void A_plan_is_made_for_two_hours_from_what_is_being_watched()
    {
        Service.Get(Queue, new[] { Show(Sitcom, "Sitcom", 8, 22), Show(Drama, "Drama", 8, 58) });

        var cut = Open();

        Assert.Equal(["Drama", "Sitcom"], Planned(cut).Order());
        Assert.Contains("of 2 h", cut.Find(".tonight-summary").TextContent);
        Assert.Contains("active", cut.FindAll(".tonight-controls .chip").Single(c => c.TextContent == "2 h").ClassName);
        Assert.StartsWith("episodes/", cut.Find(".tonight-actions a.btn").GetAttribute("href"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_time_and_one_show_come_from_the_address_and_a_chip_puts_its_choice_there()
    {
        Service.Get(Queue, new[] { Show(Sitcom, "Sitcom", 8, 22), Show(Drama, "Drama", 8, 58) });
        var cut = Open("tonight?minutes=60&one=true");
        Assert.Single(Planned(cut));
        Assert.Contains("of 1 h", cut.Find(".tonight-summary").TextContent);

        cut.FindAll(".tonight-controls .chip").Single(c => c.TextContent == "3 h").Click();

        Assert.Contains("minutes=180", Address.Uri);
        Assert.Contains("one=True", Address.Uri, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_show_swapped_out_leaves_the_plan_until_the_swaps_are_undone()
    {
        Service.Get(Queue, new[] { Show(Sitcom, "Sitcom", 8, 22), Show(Drama, "Drama", 8, 58) });
        var cut = Open();
        var first = Planned(cut)[0];

        cut.Find("ol.tonight-plan > li button.link").Click();
        cut.WaitForAssertion(() => Assert.DoesNotContain(first, Planned(cut)));

        cut.FindAll(".tonight-actions button").Single(b => b.TextContent == "Undo swaps").Click();
        cut.WaitForAssertion(() => Assert.Contains(first, Planned(cut)));
    }

    [Fact]
    public void Nothing_fits_says_how_long_the_shortest_episode_is()
    {
        Service.Get(Queue, new[] { Show(Drama, "Drama", 8, 58) });

        var cut = Open("tonight?minutes=30");

        Assert.Contains("Nothing fits in 30 min: the shortest next episode is 58 min", cut.Find(".notice").TextContent.ReplaceLineEndings(" "));
    }

    [Fact]
    public void A_mood_that_cant_be_matched_is_said_and_the_plan_is_made_without_it()
    {
        Service.Get(Queue, new[] { Show(Sitcom, "Sitcom", 8, 22) });
        Service.Fails(HttpMethod.Post, "catalog/api/v1/shows/mood", HttpStatusCode.ServiceUnavailable);

        var cut = Open("tonight?mood=something%20cosy%20with%20a%20mystery");

        Assert.Contains("Mood matching isn't available right now", cut.Markup);
        Assert.Equal(["Sitcom"], Planned(cut));
        Assert.Equal("something cosy with a mystery", cut.Find(".tonight-controls input[type=text]").GetAttribute("value"));
    }

    [Fact]
    public void Marking_the_plan_watched_sends_its_episodes_and_plans_again_from_what_is_left()
    {
        var sitcom = Show(Sitcom, "Sitcom", 3, 22);
        Service.Get(Queue, new[] { sitcom });
        var cut = Open("tonight?minutes=60");
        Service.On(HttpMethod.Post, WatchedPath, _ =>
        {
            Service.Get(Queue, new[] { sitcom with { Episodes = [.. sitcom.Episodes.Skip(2)] } });
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });

        cut.FindAll("button").Single(b => b.TextContent == "I watched all of this").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("ul.tonight-episodes > li")));
        var sent = Assert.Single(Service.Sent(HttpMethod.Post, WatchedPath));
        Assert.Contains(sitcom.Episodes[0].EpisodeId.ToString(), sent);
        Assert.Contains(sitcom.Episodes[1].EpisodeId.ToString(), sent);
        Assert.DoesNotContain(sitcom.Episodes[2].EpisodeId.ToString(), sent);
    }
}
