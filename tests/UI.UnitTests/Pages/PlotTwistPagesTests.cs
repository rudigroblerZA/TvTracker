using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;
using TvTracker.UI.Services;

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

    private static readonly LeagueQuestion Deaths = new(Guid.NewGuid(), "number", "How many main characters die?", [], 15);
    private static readonly LeaguePlayer[] AnnAndBob = [new("ann", "Ann", 2), new("bob", "Bob", 1)];

    private static League TheLeague(bool locked = false, params LeagueQuestion[] questions) =>
        new(LeagueId, GroupId, "Sunday crew", Severance, "Severance", null, 2, 10, Airs, locked, questions,
            locked ? League.LockedState : League.Open, Playing: true, QuestionCount: questions.Length, Players: AnnAndBob);

    private static string QuestionPath(LeagueQuestion question) => $"social/api/v1/questions/{question.Id}/answer-vote";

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
        cut.Find("[aria-label='Question 2']").Input("Who gets the last line?");
        cut.Find("[aria-label=\"Question 2's options, one a line\"]").Input("Mark\n Helly \n\n");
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
        Assert.DoesNotContain("Save my picks", cut.Markup);
    }

    [Fact]
    public void A_league_that_isnt_there_says_so()
    {
        var cut = Open<LeaguePage>(p => p.Add(l => l.Id, LeagueId));

        Assert.Contains("This league isn't here, or you're not in its group.", cut.Markup);
    }

    [Fact]
    public void A_member_who_isnt_playing_is_shown_no_questions_until_they_join()
    {
        Service.Get(LeaguePath, TheLeague() with { Playing = false, QuestionCount = 2 });
        Service.On(HttpMethod.Post, $"{LeaguePath}/players", _ => Service.Json(TheLeague(false, Cliffhanger, LastLine)));
        var cut = Open<LeaguePage>(p => p.Add(l => l.Id, LeagueId));

        Assert.Contains("2 questions, and 2 players so far.", cut.Markup);
        Assert.Empty(cut.FindAll(".league-questions"));
        Click(cut, "Play");

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".league-questions > li").Count));
    }

    [Fact]
    public void A_player_answers_each_kind_of_question_and_saves()
    {
        Service.Get(LeaguePath, TheLeague(false, Cliffhanger, LastLine with { Mine = "Mark" }, Deaths));
        Service.On(HttpMethod.Put, $"{LeaguePath}/predictions", _ => Service.Json(TheLeague(false, Cliffhanger with { Mine = "yes" }, LastLine, Deaths with { Mine = "2" })));
        var cut = Open<LeaguePage>(p => p.Add(l => l.Id, LeagueId));

        // What they answered before is there, and nothing to save yet.
        Assert.Equal("true", cut.FindAll("[aria-label='Your answer to: Who gets the last line?'] button").Single(b => b.TextContent.Trim() == "Mark").GetAttribute("aria-pressed"));
        Assert.True(cut.FindAll("button").Single(b => b.TextContent == "Save my picks").HasAttribute("disabled"));
        Assert.Contains("Ann · 2 of 3 answered", cut.Markup);
        cut.FindAll("[aria-label='Your answer to: Does it end on a cliffhanger?'] button").Single(b => b.TextContent.Trim() == "Yes").Click();
        // Choosing the chosen one again takes it back.
        cut.FindAll("[aria-label='Your answer to: Who gets the last line?'] button").Single(b => b.TextContent.Trim() == "Mark").Click();
        cut.Find("[aria-label='Your answer to: How many main characters die?']").Change("2");
        Click(cut, "Save my picks");

        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        Assert.Equal([$$"""{"answers":[{"questionId":"{{Cliffhanger.Id}}","value":"yes"},{"questionId":"{{LastLine.Id}}","value":null},{"questionId":"{{Deaths.Id}}","value":"2"}]}"""],
            Service.Sent(HttpMethod.Put, $"{LeaguePath}/predictions"));
        Assert.Equal("false", cut.FindAll("[aria-label='Your answer to: Who gets the last line?'] button").Single(b => b.TextContent.Trim() == "Mark").GetAttribute("aria-pressed"));
    }

    private static LeaguePick[] Picks(string ann, string bob) => [new("ann", "Ann", ann), new("bob", "Bob", bob)];

    [Fact]
    public void A_locked_league_shows_everyones_answers_and_keeps_how_it_went_until_asked_twice()
    {
        var hidden = TheLeague(true, Cliffhanger with { Picks = Picks("yes", "no") }, Deaths) with { State = League.Scored };
        Service.Get(LeaguePath, hidden);
        var cut = Open<LeaguePage>(p => p.Add(l => l.Id, LeagueId));

        Assert.Contains("Ann: Yes · Bob: No", cut.Markup);
        Assert.Contains("Nobody answered this one.", cut.Markup);
        Assert.Contains("Results are in. Mark the episode watched to see them.", cut.Markup);
        Assert.Equal($"shows/{Severance}", cut.Find("a[href^='shows/']").GetAttribute("href"));
        Assert.DoesNotContain("Answer:", cut.Markup);
        Assert.Empty(cut.FindAll(".league-scores"));

        Click(cut, "Show me anyway");
        Assert.Contains("This shows what happened in the episode.", cut.Markup);
        Assert.DoesNotContain(Service.Calls, c => c.Contains("spoilers", StringComparison.Ordinal));
        Service.Get($"{LeaguePath}?spoilers=true", hidden with
        {
            ResultsShown = true,
            Players = [new("bob", "Bob", 1, 10), new("ann", "Ann", 2, 0)],
            Questions = [Cliffhanger with { Picks = Picks("yes", "no"), Result = new QuestionResult(true, "no", null, null, []) }, Deaths with { Result = new QuestionResult(true, null, null, null, []) }]
        });
        Click(cut, "Yes, show me");

        cut.WaitForAssertion(() => Assert.Contains("Answer: No", cut.Markup));
        Assert.Contains("No answer: those who watched were split, so nobody scores.", cut.Markup);
        Assert.Equal(["Bob 10 points", "Ann 0 points"], cut.FindAll(".league-scores li").Select(li => li.TextContent.Trim()));
        // Seeing isn't settling: nothing to say what happened with.
        Assert.Empty(cut.FindAll(".league-settle"));
    }

    [Fact]
    public void A_player_who_has_watched_says_what_happened()
    {
        var settles = Airs.AddDays(1);
        var watched = TheLeague(true, Cliffhanger with { Picks = Picks("yes", "no"), Result = new QuestionResult(false, null, settles, null, [new AnswerTally("yes", 1)]) }) with
        {
            State = League.Settling,
            Watched = true,
            ResultsShown = true,
            Players = [new("ann", "Ann", 1, 0), new("bob", "Bob", 1, 0)]
        };
        Service.Get(LeaguePath, watched);
        Service.On(HttpMethod.Put, QuestionPath(Cliffhanger), _ => Service.Json(watched with
        {
            State = League.Scored,
            Players = [new("ann", "Ann", 1, 10), new("bob", "Bob", 1, 0)],
            Questions = [Cliffhanger with { Picks = Picks("yes", "no"), Result = new QuestionResult(true, "yes", null, "yes", [new AnswerTally("yes", 2)]) }]
        }));
        var cut = Open<LeaguePage>(p => p.Add(l => l.Id, LeagueId));

        Assert.Contains("Said so far: Yes (1)", cut.Markup);
        Assert.Contains($"Final {settles.ToLocalTime():ddd d MMM HH:mm}, or sooner if enough of you agree.", cut.Markup);
        Assert.DoesNotContain("Mark the episode watched", cut.Markup);
        cut.FindAll("[aria-label='What happened: Does it end on a cliffhanger?'] button").Single(b => b.TextContent.Trim() == "Yes").Click();

        cut.WaitForAssertion(() => Assert.Contains("Answer: Yes", cut.Markup));
        Assert.Equal(["""{"value":"yes"}"""], Service.Sent(HttpMethod.Put, QuestionPath(Cliffhanger)));
        Assert.Contains("Scored: every answer is final.", cut.Markup);
        Assert.Equal("Scoreboard", cut.FindAll("h2")[0].TextContent);
        Assert.Empty(cut.FindAll(".league-settle"));
    }

    [Fact]
    public void A_groups_page_says_where_each_league_is_and_whether_the_member_plays()
    {
        HasGroup();
        Service.Get($"{GroupPath}/leagues", new[]
        {
            new LeagueSummary(LeagueId, Severance, "Severance", null, 2, 10, Airs, true, 5, League.Scored, Playing: true),
            new LeagueSummary(Guid.NewGuid(), Guid.NewGuid(), "Devs", null, 1, 8, Airs, true, 3, League.Settling)
        });

        var cut = Open<GroupPage>(p => p.Add(g => g.Id, GroupId));

        cut.WaitForAssertion(() => Assert.Contains("5 questions · results are in · you're playing", cut.Markup));
        Assert.Contains("3 questions · being settled · you're not playing", cut.Markup);
    }

    [Fact]
    public void Asking_to_see_one_leagues_results_anyway_doesnt_ask_for_the_next_leagues()
    {
        var other = Guid.Parse("71000000-0000-0000-0000-000000000009");
        var hidden = TheLeague(true, Cliffhanger with { Picks = Picks("yes", "no") }) with { State = League.Scored };
        Service.Get(LeaguePath, hidden);
        Service.Get($"{LeaguePath}?spoilers=true", hidden with { ResultsShown = true, Questions = [Cliffhanger with { Result = new QuestionResult(true, "no", null, null, []) }] });
        Service.Get($"social/api/v1/leagues/{other}", hidden with { Id = other, ShowTitle = "Devs" });
        var cut = Open<LeaguePage>(p => p.Add(l => l.Id, LeagueId));
        Click(cut, "Show me anyway");
        Click(cut, "Yes, show me");
        cut.WaitForAssertion(() => Assert.Contains("Answer: No", cut.Markup));

        // The same page, as a link from one league to another leaves it.
        cut.Render(p => p.Add(l => l.Id, other));

        cut.WaitForAssertion(() => Assert.Equal("Devs S02E10", cut.Find("h1").TextContent));
        Assert.DoesNotContain(Service.Calls, c => c.Contains($"{other}?spoilers", StringComparison.Ordinal));
        Assert.DoesNotContain("Answer:", cut.Markup);
        Assert.Contains("Show me anyway", cut.FindAll("button").Select(b => b.TextContent));
    }

    private void Kept(string key, LeagueDraft draft) =>
        Device.Drafts[key] = System.Text.Json.JsonSerializer.Serialize(new { UserId = "ann", Form = draft });

    [Fact]
    public void Questions_being_changed_when_the_session_ends_are_kept_and_unchanged_ones_arent()
    {
        Service.Get(LeaguePath, TheLeague(false, Cliffhanger, LastLine));
        Service.Get($"{GroupPath}/league-offers", Offers());
        var cut = Open<LeaguePage>(p => p.Add(l => l.Id, LeagueId));
        Click(cut, "Change the questions");
        cut.WaitForElement("[aria-label='Question 1']");

        Connection.ReportSessionEnded();
        Assert.Empty(Device.Drafts);
        Connection.ClearSessionEnded();

        cut.Find("[aria-label='Question 1']").Input("Does it end on a cl");
        Connection.ReportSessionEnded();

        Assert.Contains("Does it end on a cl", Device.Drafts[$"league:{LeagueId}"]);
    }

    [Fact]
    public void Kept_questions_are_back_in_the_form_with_the_templates()
    {
        Service.Get(LeaguePath, TheLeague(false, Cliffhanger));
        Service.Get($"{GroupPath}/league-offers", Offers());
        Kept($"league:{LeagueId}", new([QuestionDraft.Of(LastLine), new() { Text = "Who is behind the do" }]));

        var cut = Open<LeaguePage>(p => p.Add(l => l.Id, LeagueId));

        cut.WaitForAssertion(() => Assert.Equal("Who is behind the do", cut.Find("[aria-label='Question 2']").GetAttribute("value")));
        Assert.Equal("Mark\nHelly", cut.Find("[aria-label=\"Question 1's options, one a line\"]").GetAttribute("value"));
        Assert.Contains("Is there a time jump?", cut.Markup);
        Assert.Empty(Device.Drafts);
    }

    [Fact]
    public void Kept_questions_dont_open_a_league_that_has_locked_since()
    {
        Service.Get(LeaguePath, TheLeague(true, Cliffhanger));
        Kept($"league:{LeagueId}", new([QuestionDraft.Of(LastLine)]));

        var cut = Open<LeaguePage>(p => p.Add(l => l.Id, LeagueId));

        cut.WaitForAssertion(() => Assert.Empty(Device.Drafts));
        Assert.DoesNotContain("Save the questions", cut.Markup);
    }

    [Fact]
    public void Reading_the_league_again_leaves_the_questions_being_written()
    {
        Service.Get(LeaguePath, TheLeague(false, Cliffhanger));
        Service.Get($"{GroupPath}/league-offers", Offers());
        var cut = Open<LeaguePage>(p => p.Add(l => l.Id, LeagueId));
        Click(cut, "Change the questions");
        cut.WaitForElement("[aria-label='Question 1']").Input("Half a quest");

        // As when the phone app signs in again with the page as it was.
        cut.Render(p => p.Add(l => l.Id, LeagueId));

        Assert.Equal("Half a quest", cut.Find("[aria-label='Question 1']").GetAttribute("value"));
    }

    [Fact]
    public void A_new_leagues_questions_and_episode_are_kept_and_come_back()
    {
        Service.Get($"{GroupPath}/league-offers", Offers(Episode(Finale, "Severance"), Episode(OtherFinale, "Andor")));
        var cut = Open<StartLeaguePage>(p => p.Add(s => s.GroupId, GroupId));
        cut.Find("button[aria-label='Andor S02E10']").Click();
        Click(cut, "Add a question");
        cut.Find("[aria-label='Question 1']").Input("Who wi");

        Connection.ReportSessionEnded();
        cut.Dispose();
        var kept = Device.Drafts[$"new-league:{GroupId}"];
        Assert.Contains("Who wi", kept);
        Connection.ClearSessionEnded();
        // Another tab's services would have only what the browser holds; here the drafts' own copy is as good.
        var again = Render<StartLeaguePage>(p => p.Add(s => s.GroupId, GroupId));

        again.WaitForAssertion(() => Assert.Equal("Who wi", again.Find("[aria-label='Question 1']").GetAttribute("value")));
        Assert.Equal("true", again.Find("button[aria-label='Andor S02E10']").GetAttribute("aria-checked"));
    }
}
