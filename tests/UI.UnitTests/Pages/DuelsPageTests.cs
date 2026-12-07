using System.Net;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Episode duels: two watched episodes of a show at a time, the member picks the better, and their own ranking of
/// the show builds from the answers.
/// </summary>
public partial class DuelsPageTests : PageTests
{
    private static readonly Guid Show = Guid.NewGuid();

    private static readonly string Duels = $"ratings/api/v1/shows/{Show}/duels";

    private static readonly Episode Pilot = Of(1, 1, "Good News About Hell", new DateTimeOffset(2022, 2, 18, 2, 0, 0, TimeSpan.Zero));

    private static readonly Episode Finale = Of(1, 9, "The We We Are", new DateTimeOffset(2022, 4, 8, 2, 0, 0, TimeSpan.Zero));

    private static readonly Episode Return = Of(2, 1, "Hello, Ms. Cobel");

    private static Episode Of(int season, int number, string title, DateTimeOffset? aired = null) =>
        new(Guid.NewGuid(), Show, season, number, title, null, aired, 50, EpisodeLabel.None);

    private static DuelState State(Episode? first, Episode? second, int duels = 0, int watched = 9, params DuelRank[] ranking) =>
        new(watched, duels, first is null || second is null ? null : new DuelPair(first.Id, second.Id), ranking);

    private static DuelRank Rank(Episode episode, int wins, int losses) => new(episode.Id, 1500 + 16 * (wins - losses), wins, losses);

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private static string Text(IElement element) => Spaces().Replace(element.TextContent, " ").Trim();

    private void Knows(params Episode[] episodes)
    {
        foreach (var episode in episodes)
        {
            Service.Get($"catalog/api/v1/episodes/{episode.Id}", episode);
        }
    }

    private void Titled(Guid show, string title) => Service.Get($"catalog/api/v1/shows/{show}",
        new ShowDetail(show, title, null, null, null, null, ShowStatus.Airing, null, [], [], [], "US", [], null, null, null));

    /// <summary>
    /// The page for Severance, opened by a member once their duels are in or have failed.
    /// </summary>
    private IRenderedComponent<DuelsPage> Open(DuelState? state = null)
    {
        SignIn();
        Titled(Show, "Severance");
        Knows(Pilot, Finale, Return);
        if (state is not null)
        {
            Service.Get(Duels, state);
        }
        var cut = Render<DuelsPage>(p => p.Add(x => x.ShowId, Show));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    private static List<string> Options(IRenderedComponent<DuelsPage> cut) => [.. cut.FindAll(".duel-option").Select(o => string.Join(" ", o.Children.Select(Text)))];

    private static List<string> Ranking(IRenderedComponent<DuelsPage> cut) => [.. cut.FindAll(".duel-ranking li").Select(Text)];

    private static IElement Button(IRenderedComponent<DuelsPage> cut, string text) => cut.FindAll("button").Single(b => Text(b) == text);

    [Fact]
    public void A_visitor_is_asked_to_sign_in_and_shown_no_pair()
    {
        Titled(Show, "Severance");
        Knows(Pilot, Finale);
        Service.Get(Duels, State(Pilot, Finale));

        var cut = Render<DuelsPage>(p => p.Add(x => x.ShowId, Show));

        cut.WaitForAssertion(() => Assert.Contains("Sign in to rank the episodes you've watched.", cut.Markup));
        Assert.Empty(cut.FindAll(".duel-option"));
        Assert.DoesNotContain("Good News About Hell", cut.Markup);
    }

    [Fact]
    public void The_pair_is_two_episodes_to_pick_from_each_with_its_code_title_and_the_month_it_aired()
    {
        var cut = Open(State(Pilot, Return, duels: 4, watched: 9));

        Assert.Equal(["S01E01 Good News About Hell February 2022", "S02E01 Hello, Ms. Cobel"], Options(cut));
        Assert.Contains("· 4 answers over 9 watched episodes", cut.Markup);
        var back = cut.Find("a");
        Assert.Equal("← Severance", back.TextContent);
        Assert.Equal($"shows/{Show}", back.GetAttribute("href"));
        // Nothing answered yet for the ranking to be made of.
        Assert.DoesNotContain("Your ranking", cut.Markup);
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_single_answer_is_counted_as_one()
    {
        var cut = Open(State(Pilot, Finale, duels: 1, watched: 2));

        Assert.Contains("· 1 answer over 2 watched episodes", cut.Markup);
    }

    [Fact]
    public void With_fewer_than_two_episodes_watched_it_says_to_watch_more_of_the_show()
    {
        var cut = Open(State(null, null, watched: 1));

        Assert.Contains("Watch at least two episodes of Severance to start ranking them.", cut.Markup);
        Assert.Empty(cut.FindAll(".duel-option"));
        Assert.DoesNotContain("Can't decide", cut.Markup);
        Assert.DoesNotContain("Your ranking", cut.Markup);
    }

    [Fact]
    public void A_show_the_catalog_doesnt_name_is_this_show_and_its_link_goes_back_to_it()
    {
        SignIn();
        Service.Get(Duels, State(null, null, watched: 0));

        var cut = Render<DuelsPage>(p => p.Add(x => x.ShowId, Show));

        cut.WaitForAssertion(() => Assert.Contains("Watch at least two episodes of this show to start ranking them.", cut.Markup));
        Assert.Equal("← Back to the show", cut.Find("a").TextContent);
        Assert.Equal($"shows/{Show}", cut.Find("a").GetAttribute("href"));
    }

    [Fact]
    public void Picking_an_episode_sends_it_as_the_winner_and_the_other_as_the_loser_and_shows_the_next_pair()
    {
        var cut = Open(State(Pilot, Finale));
        Service.On(HttpMethod.Post, Duels, _ => Service.Json(State(Finale, Return, duels: 1, ranking: [Rank(Finale, 1, 0), Rank(Pilot, 0, 1)])));

        cut.FindAll(".duel-option")[1].Click();

        cut.WaitForAssertion(() => Assert.Equal(["S01E09 The We We Are April 2022", "S02E01 Hello, Ms. Cobel"], Options(cut)));
        Assert.Equal($$"""{"winnerId":"{{Finale.Id}}","loserId":"{{Pilot.Id}}"}""", Assert.Single(Service.Sent(HttpMethod.Post, Duels)));
        Assert.Contains("· 1 answer over 9 watched episodes", cut.Markup);
        Assert.Equal(["S01E09 The We We Are · 1–0", "S01E01 Good News About Hell · 0–1"], Ranking(cut));
    }

    [Fact]
    public void Picking_the_first_of_the_pair_sends_the_second_as_the_loser()
    {
        var cut = Open(State(Pilot, Finale));
        Service.On(HttpMethod.Post, Duels, _ => Service.Json(State(Finale, Return, duels: 1)));

        cut.FindAll(".duel-option")[0].Click();

        cut.WaitForAssertion(() => Assert.Single(Service.Sent(HttpMethod.Post, Duels)));
        Assert.Equal($$"""{"winnerId":"{{Pilot.Id}}","loserId":"{{Finale.Id}}"}""", Service.Sent(HttpMethod.Post, Duels)[0]);
    }

    [Fact]
    public void Cant_decide_asks_for_another_pair_and_records_nothing()
    {
        var cut = Open(State(Pilot, Finale, duels: 2));
        Service.Get(Duels, State(Pilot, Return, duels: 2));

        Button(cut, "Can't decide, show me another pair").Click();

        cut.WaitForAssertion(() => Assert.Equal(["S01E01 Good News About Hell February 2022", "S02E01 Hello, Ms. Cobel"], Options(cut)));
        Assert.Empty(Service.Sent(HttpMethod.Post, Duels));
        Assert.Equal(2, Service.Queries(Duels).Count);
        Assert.Contains("· 2 answers over 9 watched episodes", cut.Markup);
    }

    [Fact]
    public void The_ranking_lists_each_episode_in_the_order_given_with_its_wins_and_losses_and_a_link_to_it()
    {
        var cut = Open(State(Pilot, Finale, duels: 5, ranking: [Rank(Finale, 3, 0), Rank(Return, 2, 2), Rank(Pilot, 0, 3)]));

        Assert.Equal(["S01E09 The We We Are · 3–0", "S02E01 Hello, Ms. Cobel · 2–2", "S01E01 Good News About Hell · 0–3"], Ranking(cut));
        Assert.Equal([$"episodes/{Finale.Id}", $"episodes/{Return.Id}", $"episodes/{Pilot.Id}"], cut.FindAll(".duel-ranking a").Select(a => a.GetAttribute("href")));
        // Three fit: there are no more to show.
        Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent.StartsWith("Show all", StringComparison.Ordinal));
    }

    [Fact]
    public void A_ranking_stands_without_a_pair_once_every_pair_is_answered()
    {
        var cut = Open(State(null, null, duels: 1, watched: 2, ranking: [Rank(Finale, 1, 0), Rank(Pilot, 0, 1)]));

        Assert.Equal(["S01E09 The We We Are · 1–0", "S01E01 Good News About Hell · 0–1"], Ranking(cut));
        Assert.Empty(cut.FindAll(".duel-option"));
    }

    [Fact]
    public void A_long_ranking_shows_its_first_ten_until_all_are_asked_for_and_only_then_asks_about_the_rest()
    {
        var season = Enumerable.Range(1, 12).Select(n => Of(3, n, $"Chapter {n}")).ToArray();
        Knows(season);
        var cut = Open(State(Pilot, Finale, duels: 30, watched: 14, ranking: [.. season.Select((e, i) => Rank(e, 12 - i, i))]));

        Assert.Equal(10, Ranking(cut).Count);
        Assert.Equal("S03E10 Chapter 10 · 3–9", Ranking(cut)[^1]);
        Assert.DoesNotContain(Service.Calls, c => c == $"GET catalog/api/v1/episodes/{season[10].Id}");

        Button(cut, "Show all 12").Click();

        cut.WaitForAssertion(() => Assert.Equal("S03E12 Chapter 12 · 1–11", Ranking(cut)[^1]));
        Assert.Equal(12, Ranking(cut).Count);
        Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent.StartsWith("Show all", StringComparison.Ordinal));
        // Each episode is asked about once, however often the page draws it.
        Assert.Single(Service.Calls, c => c == $"GET catalog/api/v1/episodes/{season[0].Id}");
    }

    [Fact]
    public void Start_over_forgets_the_duels_and_shows_what_is_left()
    {
        var cut = Open(State(Pilot, Finale, duels: 3, ranking: [Rank(Finale, 3, 0), Rank(Pilot, 0, 3)]));
        Service.Get(Duels, State(Pilot, Return));

        Button(cut, "Start over").Click();

        cut.WaitForAssertion(() => Assert.DoesNotContain("Your ranking", cut.Markup));
        Assert.Contains($"DELETE {Duels}", Service.Calls);
        // Asked again only once the duels were forgotten.
        Assert.Equal($"GET {Duels}", Service.Calls[Service.Calls.ToList().IndexOf($"DELETE {Duels}") + 1]);
        Assert.Equal(["S01E01 Good News About Hell February 2022", "S02E01 Hello, Ms. Cobel"], Options(cut));
        Assert.Contains("· 0 answers over 9 watched episodes", cut.Markup);
    }

    [Fact]
    public void Duels_that_cant_be_loaded_say_so_and_trying_again_loads_them()
    {
        Service.Fails(HttpMethod.Get, Duels);
        var cut = Open();

        var alert = cut.WaitForElement("[role=alert]");
        Assert.Contains("Something went wrong on our side. Please try again.", alert.TextContent);
        Assert.DoesNotContain("Loading…", cut.Markup);
        Assert.Empty(cut.FindAll(".duel-option"));

        Service.Get(Duels, State(Pilot, Finale));
        alert.QuerySelector("button")!.Click();

        cut.WaitForAssertion(() => Assert.Equal(2, Options(cut).Count));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void Without_a_connection_it_says_so()
    {
        Service.Unreachable = true;
        var cut = Open();

        Assert.Contains("Can't connect right now. Check your connection.", cut.WaitForElement("[role=alert]").TextContent);
        Assert.DoesNotContain("Loading…", cut.Markup);
    }

    [Fact]
    public void An_answer_that_isnt_taken_says_so_keeps_the_pair_and_can_be_given_again()
    {
        var cut = Open(State(Pilot, Finale));
        Service.Fails(HttpMethod.Post, Duels);

        cut.FindAll(".duel-option")[0].Click();

        cut.WaitForElement("[role=alert]");
        Assert.Equal(["S01E01 Good News About Hell February 2022", "S01E09 The We We Are April 2022"], Options(cut));
        Assert.All(cut.FindAll(".duel-option"), option => Assert.False(option.HasAttribute("disabled")));

        Service.On(HttpMethod.Post, Duels, _ => Service.Json(State(Finale, Return, duels: 1)));
        cut.FindAll(".duel-option")[0].Click();

        cut.WaitForAssertion(() => Assert.Equal(["S01E09 The We We Are April 2022", "S02E01 Hello, Ms. Cobel"], Options(cut)));
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Equal(2, Service.Sent(HttpMethod.Post, Duels).Count);
    }

    [Fact]
    public void A_start_over_that_fails_says_so_and_keeps_the_ranking()
    {
        var cut = Open(State(Pilot, Finale, duels: 3, ranking: [Rank(Finale, 3, 0), Rank(Pilot, 0, 3)]));
        Service.Fails(HttpMethod.Delete, Duels, HttpStatusCode.ServiceUnavailable);

        Button(cut, "Start over").Click();

        cut.WaitForElement("[role=alert]");
        Assert.Equal(2, Ranking(cut).Count);
        Assert.False(Button(cut, "Start over").HasAttribute("disabled"));
    }

    [Fact(Skip = "BUG: a read of the duels answered 404 leaves the page on 'Loading…' for good, with nothing said")]
    public void Duels_the_service_has_no_answer_for_stop_waiting()
    {
        // Nothing answers: the client reads the 404 as no duels at all.
        SignIn();
        Titled(Show, "Severance");

        var cut = Render<DuelsPage>(p => p.Add(x => x.ShowId, Show));

        cut.WaitForAssertion(() => Assert.Contains($"GET {Duels}", Service.Calls));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup), TimeSpan.FromSeconds(2));
    }

    [Fact(Skip = "BUG: an answer that comes back empty sets the state to null, and the page goes back to 'Loading…' for good")]
    public void An_answer_the_service_takes_without_sending_the_next_pair_stops_waiting()
    {
        // Nothing answers the change: a 204, which the client reads as no state.
        var cut = Open(State(Pilot, Finale));

        cut.FindAll(".duel-option")[0].Click();

        cut.WaitForAssertion(() => Assert.Single(Service.Sent(HttpMethod.Post, Duels)));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup), TimeSpan.FromSeconds(2));
    }

    [Fact(Skip = "BUG: 'Show all' loads the episodes outside ApiCall.TryAsync, so a failed read is an unhandled exception instead of the notice")]
    public void The_rest_of_a_ranking_that_cant_be_loaded_says_so()
    {
        var season = Enumerable.Range(1, 12).Select(n => Of(3, n, $"Chapter {n}")).ToArray();
        Knows(season);
        Service.Fails(HttpMethod.Get, $"catalog/api/v1/episodes/{season[11].Id}");
        var cut = Open(State(Pilot, Finale, duels: 30, watched: 14, ranking: [.. season.Select((e, i) => Rank(e, 12 - i, i))]));

        Button(cut, "Show all 12").Click();

        cut.WaitForElement("[role=alert]");
    }

    [Fact(Skip = "BUG: the title is kept from the first show (title ??=), so another show's duels are headed with the first show's name")]
    public void Going_to_another_shows_duels_names_that_show()
    {
        var other = Guid.NewGuid();
        Titled(other, "Lost");
        Service.Get($"ratings/api/v1/shows/{other}/duels", State(null, null, watched: 1));
        var cut = Open(State(Pilot, Finale));

        cut.Render(p => p.Add(x => x.ShowId, other));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".duel-option")));
        Assert.Equal("← Lost", cut.Find("a").TextContent);
        Assert.Contains("Watch at least two episodes of Lost to start ranking them.", cut.Markup);
    }

    [Fact(Skip = "BUG: an episode of the pair the catalog answers 404 for stays 'Loading…' in its button for good")]
    public void An_episode_the_catalog_no_longer_has_doesnt_wait_for_ever_in_the_pair()
    {
        var gone = Of(1, 5, "Removed");

        var cut = Open(State(Pilot, gone));
        cut.WaitForAssertion(() => Assert.Contains($"GET catalog/api/v1/episodes/{gone.Id}", Service.Calls));

        Assert.DoesNotContain("Loading…", cut.Markup);
    }
}
