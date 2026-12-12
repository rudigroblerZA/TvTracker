using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Plot twist: a group's leagues on its page, starting one, and a league with its questions.
/// </summary>
public class PlotTwistPagesTests : PageTests
{
    private static readonly Guid GroupId = Guid.Parse("71000000-0000-0000-0000-000000000001");
    private static readonly Guid LeagueId = Guid.Parse("71000000-0000-0000-0000-000000000002");
    private static readonly Guid Severance = Guid.Parse("71000000-0000-0000-0000-000000000003");
    private static readonly Guid Finale = Guid.Parse("71000000-0000-0000-0000-000000000004");
    private static readonly Guid OtherFinale = Guid.Parse("71000000-0000-0000-0000-000000000005");
    private static readonly DateTime Airs = new(2026, 12, 20, 2, 0, 0, DateTimeKind.Utc);

    private static string GroupPath => $"social/api/v1/groups/{GroupId}";

    private static string LeaguePath => $"social/api/v1/leagues/{LeagueId}";

    private NavigationManager Address => Services.GetRequiredService<NavigationManager>();

    private static readonly LeagueQuestion Cliffhanger = new(Guid.NewGuid(), "yes-no", "Does it end on a cliffhanger?", [], 10);
    private static readonly LeagueQuestion LastLine = new(Guid.NewGuid(), "pick-one", "Who gets the last line?", ["Mark", "Helly"], 15);

    private static League TheLeague(bool locked = false, params LeagueQuestion[] questions) =>
        new(LeagueId, GroupId, "Sunday crew", Severance, "Severance", null, 2, 10, Airs, locked, questions);

    private static LeagueOffers Offers(params LeagueEpisode[] episodes) =>
        new(episodes, [new QuestionTemplate("yes-no", "Is there a time jump?"), new QuestionTemplate("number", "How many minutes long is it?")], 10);

    private static LeagueEpisode Episode(Guid id, string title) => new(id, Guid.NewGuid(), title, null, 2, 10, Airs);

    private IRenderedComponent<T> Open<T>(Action<ComponentParameterCollectionBuilder<T>> parameters) where T : IComponent
    {
        FlagsOn.Add(TvTracker.FeatureFlags.PlotTwist);
        SignIn();
        var cut = Render(parameters);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    private static void Click(IRenderedComponent<IComponent> cut, string text) => cut.FindAll("button").Single(b => b.TextContent.Trim() == text).Click();

    private void HasGroup() => Service.Get(GroupPath, new WatchGroup(GroupId, "Sunday crew", [new GroupMember("ann", "Ann", null, true)], null, [], 10));

    [Fact]
    public void A_groups_page_lists_its_leagues_and_offers_to_start_one()
    {
        HasGroup();
        Service.Get($"{GroupPath}/leagues", new[] { new LeagueSummary(LeagueId, Severance, "Severance", null, 2, 10, Airs, false, 5) });

        var cut = Open<GroupPage>(p => p.Add(g => g.Id, GroupId));

        cut.WaitForAssertion(() => Assert.Equal($"leagues/{LeagueId}", cut.Find("a[href^='leagues/']").GetAttribute("href")));
        Assert.Equal("Severance S02E10", cut.Find("a[href^='leagues/']").TextContent);
        Assert.Contains($"5 questions · locks {Airs.ToLocalTime():d MMM HH:mm}", cut.Markup);
        Assert.NotNull(cut.Find($"a[href='groups/{GroupId}/leagues/new']"));
    }

    [Fact]
    public void A_locked_league_says_so()
    {
        HasGroup();
        Service.Get($"{GroupPath}/leagues", new[] { new LeagueSummary(LeagueId, Severance, "Severance", null, 2, 10, Airs, true, 1) });

        var cut = Open<GroupPage>(p => p.Add(g => g.Id, GroupId));

        cut.WaitForAssertion(() => Assert.Contains("1 question · locked", cut.Markup));
    }

    [Fact]
    public void With_the_flag_off_the_groups_page_says_nothing_of_leagues()
    {
        HasGroup();
        SignIn();

        var cut = Render<GroupPage>(p => p.Add(g => g.Id, GroupId));

        cut.WaitForAssertion(() => Assert.Contains("Sunday crew", cut.Markup));
        Assert.DoesNotContain("Plot twist", cut.Markup);
        Assert.DoesNotContain(Service.Calls, c => c.Contains("leagues", StringComparison.Ordinal));
    }

    [Fact]
    public void Starting_a_league_sends_the_episode_and_questions_and_opens_it()
    {
        Service.Get($"{GroupPath}/league-offers", Offers(Episode(Finale, "Severance"), Episode(OtherFinale, "Devs")));
        Service.On(HttpMethod.Post, $"{GroupPath}/leagues", _ => Service.Json(TheLeague()));
        var cut = Open<StartLeaguePage>(p => p.Add(s => s.GroupId, GroupId));

        // Nothing to open yet: no episode chosen, no questions.
        Assert.True(cut.FindAll("button").Single(b => b.TextContent == "Open the league").HasAttribute("disabled"));
        cut.Find("[aria-label='Devs S02E10']").Click();
        cut.Find("[aria-label='Severance S02E10']").Click();
        Click(cut, "Is there a time jump?");
        Click(cut, "Add a question");
        cut.Find("[aria-label=\"Question 2's kind\"]").Change("pick-one");
        cut.Find("[aria-label='Question 2']").Change("Who gets the last line?");
        cut.Find("[aria-label=\"Question 2's options, one a line\"]").Change("Mark\n Helly \n\n");
        Click(cut, "Open the league");

        cut.WaitForAssertion(() => Assert.Equal($"leagues/{LeagueId}", Address.ToBaseRelativePath(Address.Uri)));
        Assert.Equal([$$"""{"episodeId":"{{Finale}}","questions":[{"kind":"yes-no","text":"Is there a time jump?","options":[]},{"kind":"pick-one","text":"Who gets the last line?","options":["Mark","Helly"]}]}"""],
            Service.Sent(HttpMethod.Post, $"{GroupPath}/leagues"));
    }

    [Fact]
    public void A_template_is_offered_once_and_a_question_can_be_removed()
    {
        Service.Get($"{GroupPath}/league-offers", Offers(Episode(Finale, "Severance")));
        var cut = Open<StartLeaguePage>(p => p.Add(s => s.GroupId, GroupId));

        // The only finale is chosen already.
        Assert.Equal("true", cut.Find("[aria-label='Severance S02E10']").GetAttribute("aria-checked"));
        Click(cut, "Is there a time jump?");

        Assert.DoesNotContain("Is there a time jump?", cut.FindAll(".chip").Select(c => c.TextContent));
        cut.Find("[aria-label='Remove question 1']").Click();
        Assert.Contains("Is there a time jump?", cut.FindAll(".chip").Select(c => c.TextContent));
        Assert.Contains("No questions yet.", cut.Markup);
    }

    [Fact]
    public void A_refusal_is_shown_and_the_questions_stay()
    {
        Service.Get($"{GroupPath}/league-offers", Offers(Episode(Finale, "Severance")));
        Service.On(HttpMethod.Post, $"{GroupPath}/leagues", _ => new HttpResponseMessage(System.Net.HttpStatusCode.Conflict));
        var cut = Open<StartLeaguePage>(p => p.Add(s => s.GroupId, GroupId));
        Click(cut, "Is there a time jump?");

        Click(cut, "Open the league");

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[role=alert]")));
        Assert.Equal("Is there a time jump?", cut.Find("[aria-label='Question 1']").GetAttribute("value"));
    }

    [Fact]
    public void With_no_finale_coming_up_there_is_nothing_to_start()
    {
        Service.Get($"{GroupPath}/league-offers", Offers());

        var cut = Open<StartLeaguePage>(p => p.Add(s => s.GroupId, GroupId));

        Assert.Contains("No finale is coming up in the next month", cut.Markup);
        Assert.DoesNotContain("Open the league", cut.Markup);
    }

    [Fact]
    public void A_league_shows_its_questions_and_when_it_locks()
    {
        Service.Get(LeaguePath, TheLeague(false, Cliffhanger, LastLine));

        var cut = Open<LeaguePage>(p => p.Add(l => l.Id, LeagueId));

        Assert.Equal("Severance S02E10", cut.Find("h1").TextContent);
        Assert.Contains($"Locks when the episode airs, {Airs.ToLocalTime():ddd d MMM HH:mm}.", cut.Markup);
        Assert.Equal(["Does it end on a cliffhanger?", "Who gets the last line?"], cut.FindAll(".league-questions .strong").Select(q => q.TextContent));
        Assert.Contains("Yes or no · 10 points", cut.Markup);
        Assert.Contains("Pick one: Mark, Helly · 15 points", cut.Markup);
        Assert.Equal($"groups/{GroupId}", cut.Find("a[href^='groups/']").GetAttribute("href"));
    }

    [Fact]
    public void A_leagues_questions_can_be_changed_before_it_locks()
    {
        Service.Get(LeaguePath, TheLeague(false, Cliffhanger, LastLine));
        Service.Get($"{GroupPath}/league-offers", Offers());
        Service.On(HttpMethod.Put, $"{LeaguePath}/questions", _ => Service.Json(TheLeague(false, LastLine)));
        var cut = Open<LeaguePage>(p => p.Add(l => l.Id, LeagueId));

        Click(cut, "Change the questions");
        cut.WaitForAssertion(() => Assert.Equal("Mark\nHelly", cut.Find("[aria-label=\"Question 2's options, one a line\"]").GetAttribute("value")));
        cut.Find("[aria-label='Remove question 1']").Click();
        Click(cut, "Save the questions");

        cut.WaitForAssertion(() => Assert.Equal(["Who gets the last line?"], cut.FindAll(".league-questions .strong").Select(q => q.TextContent)));
        Assert.Equal(["""{"questions":[{"kind":"pick-one","text":"Who gets the last line?","options":["Mark","Helly"]}]}"""],
            Service.Sent(HttpMethod.Put, $"{LeaguePath}/questions"));
    }

    [Fact]
    public void A_locked_league_cant_be_changed()
    {
        Service.Get(LeaguePath, TheLeague(true, Cliffhanger));

        var cut = Open<LeaguePage>(p => p.Add(l => l.Id, LeagueId));

        Assert.Contains("Locked: the episode has aired", cut.Markup);
        Assert.DoesNotContain("Change the questions", cut.Markup);
    }

    [Fact]
    public void A_league_that_isnt_there_says_so()
    {
        var cut = Open<LeaguePage>(p => p.Add(l => l.Id, LeagueId));

        Assert.Contains("This league isn't here, or you're not in its group.", cut.Markup);
    }
}
