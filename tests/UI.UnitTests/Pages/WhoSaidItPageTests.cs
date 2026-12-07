using System.Text.Json;
using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Who said it?: a round of lines from shows, each with the characters who might have said it. A member is asked
/// only about episodes they have watched; a visitor about popular shows' first episodes.
/// </summary>
public class WhoSaidItPageTests : PageTests
{
    private const string Path = "catalog/api/v1/quiz/who-said-it", Follows = "tracking/api/v1/follows", Progress = "tracking/api/v1/progress";

    private static readonly Guid Severance = Guid.NewGuid(), Episode = Guid.NewGuid();

    private static readonly List<string> Options = ["Mark", "Helly", "Irving", "Dylan"];

    private static WhoSaidItQuestion Question(string line = "The work is mysterious and important.", string answer = "Mark") =>
        new(Severance, "Severance", null, Episode, 1, 2, line, Options, answer, "https://en.wikiquote.org/wiki/Severance");

    private static WhoSaidItRound Round(int questions, bool fromWatched = false) =>
        new(fromWatched, [.. Enumerable.Range(1, questions).Select(i => Question($"Line {i}"))]);

    private static Follow Following(Guid show, int watched, int daysAgo = 1) =>
        new(show, "A show", null, ShowStatus.Airing, WatchStatus.Watching, watched, 10, DateTime.UtcNow.AddDays(-daysAgo));

    private static ShowProgress Watched(Guid show, params Guid[] episodes) => new(show, WatchStatus.Watching, 10, 10, episodes.Length, 0, null, [], episodes);

    private static string Text(AngleSharp.Dom.IElement element) => string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// What the quiz answers whatever episodes it is sent.
    /// </summary>
    private void Answers(WhoSaidItRound round) => Service.On(HttpMethod.Post, Path, _ => Service.Json(round));

    private IRenderedComponent<WhoSaidItPage> Open(WhoSaidItRound? round = null, bool signedIn = false)
    {
        if (signedIn)
        {
            SignIn();
        }
        if (round is not null)
        {
            Answers(round);
        }
        var cut = Render<WhoSaidItPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<WhoSaidItPage> cut, string text) => cut.FindAll("button").Single(b => b.TextContent.Trim() == text);

    /// <summary>
    /// Answers the question in front, rightly or not, and goes on to the next or to the score.
    /// </summary>
    private static void Answer(IRenderedComponent<WhoSaidItPage> cut, bool rightly)
    {
        Button(cut, rightly ? "Mark" : "Helly").Click();
        cut.FindAll("button").Single(b => b.TextContent is "Next" or "See your score").Click();
    }

    // The episodes each round was asked with, in order.
    private List<List<Guid>> Asked => [.. Service.Sent(HttpMethod.Post, Path).Select(body =>
    {
        using var json = JsonDocument.Parse(body);
        return json.RootElement.GetProperty("episodeIds").EnumerateArray().Select(id => id.GetGuid()).ToList();
    })];

    [Fact]
    public void A_visitor_is_quizzed_on_popular_shows_and_told_what_signing_in_would_change()
    {
        var cut = Open(Round(2));

        Assert.Contains("These are from popular shows' first episodes. Sign in to be quizzed on what you've watched.", cut.Markup);
        Assert.Empty(Assert.Single(Asked));
        Assert.DoesNotContain(Service.Calls, c => c.Contains("tracking/", StringComparison.Ordinal));
        Assert.Equal("discover", cut.Find("a").GetAttribute("href"));
    }

    [Fact]
    public void A_member_is_quizzed_on_the_episodes_they_have_watched_of_the_shows_they_have_started()
    {
        Guid started = Guid.NewGuid(), another = Guid.NewGuid(), untouched = Guid.NewGuid(), first = Guid.NewGuid(), second = Guid.NewGuid(), third = Guid.NewGuid();
        Service.Get(Follows, new[] { Following(started, 2), Following(untouched, 0), Following(another, 1) });
        Service.Get($"{Progress}/{started}", Watched(started, first, second));
        Service.Get($"{Progress}/{another}", Watched(another, third));

        var cut = Open(Round(2, fromWatched: true), signedIn: true);

        Assert.Equal(new[] { first, second, third }.Order(), Assert.Single(Asked).Order());
        Assert.DoesNotContain($"GET {Progress}/{untouched}", Service.Calls);
        // From what they watched: nothing to explain.
        Assert.DoesNotContain("first episodes", cut.Markup);
    }

    [Fact]
    public void A_member_with_no_lines_for_their_shows_is_told_these_are_from_popular_ones()
    {
        var cut = Open(Round(2), signedIn: true);

        Assert.Contains("None of the shows you're watching have lines yet, so these are from popular shows' first episodes.", cut.Markup);
        Assert.DoesNotContain("Sign in to be quizzed", cut.Markup);
    }

    [Fact]
    public void Only_the_twenty_shows_followed_last_are_asked_about()
    {
        var shows = Enumerable.Range(1, 22).Select(i => Following(Guid.NewGuid(), 3, daysAgo: i)).ToList();
        // Not in the order followed, as the service may send them.
        Service.Get(Follows, shows.AsEnumerable().Reverse());

        Open(Round(1), signedIn: true);

        var asked = Service.Calls.Where(c => c.StartsWith($"GET {Progress}/", StringComparison.Ordinal)).ToList();
        Assert.Equal(20, asked.Count);
        Assert.Equal(shows.Take(20).Select(f => $"GET {Progress}/{f.ShowId}").Order(), asked.Order());
    }

    [Fact]
    public void A_show_whose_progress_isnt_known_is_left_out_of_what_is_sent()
    {
        Guid known = Guid.NewGuid(), unknown = Guid.NewGuid(), episode = Guid.NewGuid();
        Service.Get(Follows, new[] { Following(known, 1), Following(unknown, 4) });
        Service.Get($"{Progress}/{known}", Watched(known, episode));

        Open(Round(1), signedIn: true);

        Assert.Equal([episode], Assert.Single(Asked));
    }

    [Fact]
    public void A_question_gives_the_show_the_line_the_characters_and_where_the_line_is_from()
    {
        var cut = Open(new WhoSaidItRound(true, [Question() with { PosterUrl = "https://img.test/severance.jpg" }, Question("Line 2")]));

        var question = cut.Find("section.panel");
        Assert.Contains("Question 1 of 2 Severance", Text(question));
        Assert.Equal("The work is mysterious and important.", question.QuerySelector("blockquote")!.TextContent);
        Assert.Equal(Options, question.QuerySelectorAll(".quiz-options button").Select(b => b.TextContent));
        Assert.All(question.QuerySelectorAll(".quiz-options button"), b => Assert.False(b.HasAttribute("disabled")));
        Assert.Equal("Severance poster", question.QuerySelector("img")!.GetAttribute("alt"));
        Assert.Equal("https://en.wikiquote.org/wiki/Severance", question.QuerySelectorAll("a").Single(a => a.TextContent == "Wikiquote").GetAttribute("href"));
        Assert.Equal("https://creativecommons.org/licenses/by-sa/4.0/", question.QuerySelectorAll("a").Single(a => a.TextContent == "CC BY-SA 4.0").GetAttribute("href"));
        // Nothing of the answer until one is picked.
        Assert.DoesNotContain("Said in", question.TextContent);
        Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent is "Next" or "See your score");
    }

    [Fact]
    public void The_right_answer_is_said_to_be_right_with_the_episode_the_line_is_from()
    {
        var cut = Open(Round(2));

        Button(cut, "Mark").Click();

        Assert.Contains("Right. Said in S01E02.", Text(cut.Find("section.panel")));
        Assert.Equal($"episodes/{Episode}", cut.FindAll("a").Single(a => a.TextContent == "S01E02").GetAttribute("href"));
        Assert.All(cut.FindAll(".quiz-options button"), b => Assert.True(b.HasAttribute("disabled")));
        Assert.Equal("Mark", cut.Find(".quiz-options .right").TextContent);
        Assert.Empty(cut.FindAll(".quiz-options .wrong"));
    }

    [Fact]
    public void A_wrong_answer_is_told_who_it_was_and_both_are_marked()
    {
        var cut = Open(Round(2));

        Button(cut, "Irving").Click();

        Assert.Contains("It was Mark. Said in S01E02.", Text(cut.Find("section.panel")));
        Assert.Equal("Mark", cut.Find(".quiz-options .right").TextContent);
        Assert.Equal("Irving", cut.Find(".quiz-options .wrong").TextContent);
        Assert.All(cut.FindAll(".quiz-options button"), b => Assert.True(b.HasAttribute("disabled")));
    }

    [Fact]
    public void Next_goes_on_to_the_following_question_with_nothing_picked()
    {
        var cut = Open(Round(3));

        Button(cut, "Helly").Click();
        Button(cut, "Next").Click();

        var question = cut.Find("section.panel");
        Assert.Contains("Question 2 of 3", Text(question));
        Assert.Equal("Line 2", question.QuerySelector("blockquote")!.TextContent);
        Assert.All(question.QuerySelectorAll(".quiz-options button"), b => Assert.False(b.HasAttribute("disabled")));
        Assert.Empty(cut.FindAll(".quiz-options .right, .quiz-options .wrong"));
        Assert.DoesNotContain("Said in", question.TextContent);
    }

    [Fact]
    public void After_the_last_question_comes_the_score()
    {
        var cut = Open(Round(2));
        Answer(cut, rightly: true);

        Button(cut, "Helly").Click();
        Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent == "Next");
        Button(cut, "See your score").Click();

        Assert.Equal("1 of 2", cut.Find("section.panel h2").TextContent);
        Assert.Empty(cut.FindAll("blockquote"));
        Assert.Single(cut.FindAll("button"), b => b.TextContent == "Play again");
    }

    [Theory]
    [InlineData(5, 5, "Every one. You were paying attention.")]
    [InlineData(5, 4, "You know your shows.")]
    [InlineData(5, 3, "You know your shows.")]
    [InlineData(5, 2, "Not bad. Some characters sound alike.")]
    [InlineData(5, 1, "Time for a rewatch?")]
    [InlineData(5, 0, "Time for a rewatch?")]
    [InlineData(1, 1, "Every one. You were paying attention.")]
    [InlineData(1, 0, "Time for a rewatch?")]
    public void The_score_comes_with_a_word_on_how_it_went(int questions, int right, string verdict)
    {
        var cut = Open(Round(questions));

        for (var i = 0; i < questions; i++)
        {
            Answer(cut, rightly: i < right);
        }

        Assert.Equal($"{right} of {questions}", cut.Find("section.panel h2").TextContent);
        Assert.Equal(verdict, cut.Find("section.panel p").TextContent);
    }

    [Fact]
    public void Play_again_asks_for_a_new_round_and_starts_it_from_nothing()
    {
        var cut = Open(Round(1));
        Answer(cut, rightly: true);
        Answers(new WhoSaidItRound(false, [Question("A new line"), Question("Another")]));

        Button(cut, "Play again").Click();

        cut.WaitForAssertion(() => Assert.Equal("A new line", cut.Find("blockquote").TextContent));
        Assert.Contains("Question 1 of 2", Text(cut.Find("section.panel")));
        Assert.Equal(2, Asked.Count);
        // The score starts over too.
        Answer(cut, rightly: false);
        Answer(cut, rightly: true);
        Assert.Equal("1 of 2", cut.Find("section.panel h2").TextContent);
    }

    [Fact]
    public void With_no_lines_to_ask_about_it_says_to_come_back()
    {
        var cut = Open(new WhoSaidItRound(false, []));

        Assert.Contains("There are no lines to quiz you on yet.", cut.Markup);
        Assert.Empty(cut.FindAll("section.panel"));
        Assert.Empty(cut.FindAll("button"));
    }

    [Fact]
    public void A_round_that_cant_be_had_says_so_and_can_be_asked_for_again()
    {
        Service.Fails(HttpMethod.Post, Path);
        var cut = Open();
        Assert.Contains("Something went wrong on our side", cut.WaitForElement("[role=alert]").TextContent);
        Assert.Empty(cut.FindAll("blockquote"));

        Answers(Round(1));
        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("blockquote")));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_members_shows_that_cant_be_read_say_so_and_no_round_is_asked_for()
    {
        Service.Fails(HttpMethod.Get, Follows);

        var cut = Open(Round(1), signedIn: true);

        Assert.Contains("Something went wrong on our side", cut.WaitForElement("[role=alert]").TextContent);
        Assert.Empty(Asked);
        Assert.Empty(cut.FindAll("blockquote"));
    }

    [Fact]
    public void A_new_round_that_cant_be_had_says_so_in_place_of_the_score()
    {
        var cut = Open(Round(1));
        Answer(cut, rightly: true);
        Service.Fails(HttpMethod.Post, Path);

        Button(cut, "Play again").Click();

        Assert.Contains("Something went wrong on our side", cut.WaitForElement("[role=alert]").TextContent);
        Assert.Empty(cut.FindAll("section.panel"));
    }

    [Fact]
    public void Without_a_connection_it_says_so()
    {
        Service.Unreachable = true;

        var cut = Open();

        Assert.Contains("Can't connect right now", cut.WaitForElement("[role=alert]").TextContent);
    }

    [Fact(Skip = "BUG: when the service has no round to give (its flag is off there) the page says \"Loading…\" for good")]
    public void A_round_the_service_has_no_answer_for_says_so_and_stops_waiting()
    {
        var cut = Render<WhoSaidItPage>();

        cut.WaitForAssertion(() => Assert.Contains($"POST {Path}", Service.Calls));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
    }
}
