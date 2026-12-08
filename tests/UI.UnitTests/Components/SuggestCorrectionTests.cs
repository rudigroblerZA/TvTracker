using System.Net;
using AngleSharp.Dom;
using Bunit;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// "Suggest a correction" under a show's or an episode's details: what is wrong picked from what the page shows,
/// the right value started from the one there now, and thanks once a moderator has it to check.
/// </summary>
public class SuggestCorrectionTests : PageTests
{
    private static readonly Guid Show = Guid.Parse("50000000-0000-0000-0000-000000000001");
    private static readonly Guid Episode = Guid.Parse("e0000000-0000-0000-0000-000000000001");
    private const string CorrectionsPath = "ratings/api/v1/corrections";
    private const string Failed = "Something went wrong on our side. Please try again.";

    private static readonly Dictionary<string, string?> EpisodeNow = new()
    {
        ["episode-title"] = "Good News About Hell",
        ["episode-airdate"] = "2022-02-18",
        ["episode-runtime"] = "57",
        ["episode-summary"] = null
    };

    private static readonly Dictionary<string, string?> ShowNow = new() { ["show-summary"] = "Mark leads a team of office workers." };

    private static Correction Taken(string field, string value) =>
        new(Guid.NewGuid(), Show, null, field, null, value, null, null, "Ann", "pending", null, null, DateTime.UtcNow);

    private IRenderedComponent<SuggestCorrection> ForShow() => Render<SuggestCorrection>(p => p
        .Add(x => x.ShowId, Show)
        .Add(x => x.Context, "Severance")
        .Add(x => x.Current, ShowNow));

    private IRenderedComponent<SuggestCorrection> ForEpisode() => Render<SuggestCorrection>(p => p
        .Add(x => x.ShowId, Show)
        .Add(x => x.EpisodeId, Episode)
        .Add(x => x.Context, "Severance · S01E01")
        .Add(x => x.Current, EpisodeNow));

    private static IRenderedComponent<SuggestCorrection> Opened(IRenderedComponent<SuggestCorrection> cut)
    {
        cut.Find("button").Click();
        return cut;
    }

    private static IElement Button(IRenderedComponent<SuggestCorrection> cut, string says) =>
        cut.FindAll("button").Single(b => Text(b) == says);

    /// <summary>
    /// The box the right value goes in: the second label's, whatever kind the field makes it.
    /// </summary>
    private static IElement Value(IRenderedComponent<SuggestCorrection> cut) => cut.FindAll("form label")[1].QuerySelector("input, textarea")!;

    private static IElement Note(IRenderedComponent<SuggestCorrection> cut) => cut.FindAll("form label")[2].QuerySelector("input")!;

    private static string ValueLabel(IRenderedComponent<SuggestCorrection> cut) => Text(cut.FindAll("form label")[1]);

    [Fact]
    public void It_starts_as_a_quiet_link_that_asks_nothing_of_the_service()
    {
        var cut = ForShow();

        Assert.Equal(["Something wrong here? Suggest a correction"], Texts(cut, "button"));
        Assert.Empty(cut.FindAll("form"));
        Assert.Empty(Service.Calls);
    }

    [Fact]
    public void A_show_can_be_corrected_in_its_summary_or_something_else()
    {
        var cut = Opened(ForShow());

        Assert.Equal(["The summary", "Something else"], Texts(cut, "select option"));
        Assert.Equal(["show-summary", "other"], cut.FindAll("select option").Select(o => o.GetAttribute("value")));
    }

    [Fact]
    public void An_episode_can_be_corrected_in_its_title_date_runtime_summary_or_something_else()
    {
        var cut = Opened(ForEpisode());

        Assert.Equal(["The title", "The air date", "The runtime", "The summary", "Something else"], Texts(cut, "select option"));
    }

    [Fact]
    public void It_opens_on_the_first_field_with_the_value_there_now_to_start_from()
    {
        var cut = Opened(ForEpisode());

        Assert.Equal("episode-title", cut.Find("select").GetAttribute("value"));
        Assert.Equal("Now: Good News About Hell", Text(cut.Find("form div.small")));
        Assert.Equal("Good News About Hell", Value(cut).GetAttribute("value"));
        Assert.Equal("text", Value(cut).GetAttribute("type"));
        Assert.StartsWith("Correct value", ValueLabel(cut), StringComparison.Ordinal);
        Assert.False(Button(cut, "Send").HasAttribute("disabled"));
    }

    [Fact]
    public void The_air_date_is_a_date_and_the_runtime_a_number_each_started_from_what_is_there()
    {
        var cut = Opened(ForEpisode());

        cut.Find("select").Change("episode-airdate");

        Assert.Equal(("date", "2022-02-18"), (Value(cut).GetAttribute("type"), Value(cut).GetAttribute("value")));
        Assert.Equal("Now: 2022-02-18", Text(cut.Find("form div.small")));

        cut.Find("select").Change("episode-runtime");

        Assert.Equal(("number", "57"), (Value(cut).GetAttribute("type"), Value(cut).GetAttribute("value")));
        Assert.Equal(("1", "600"), (Value(cut).GetAttribute("min"), Value(cut).GetAttribute("max")));
    }

    [Fact]
    public void A_field_with_nothing_there_now_shows_no_current_value_and_can_not_be_sent_empty()
    {
        var cut = Opened(ForEpisode());

        cut.Find("select").Change("episode-summary");

        Assert.Empty(cut.FindAll("form div.small"));
        Assert.Equal("TEXTAREA", Value(cut).TagName);
        Assert.True(string.IsNullOrEmpty(Value(cut).GetAttribute("value")));
        Assert.True(Button(cut, "Send").HasAttribute("disabled"));
    }

    [Fact]
    public void Something_else_asks_what_it_should_say_and_starts_empty()
    {
        var cut = Opened(ForShow());

        cut.Find("select").Change("other");

        Assert.StartsWith("What should it say?", ValueLabel(cut), StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("form div.small"));
        Assert.True(string.IsNullOrEmpty(Value(cut).GetAttribute("value")));
        Assert.True(Button(cut, "Send").HasAttribute("disabled"));

        Value(cut).Input("   ");
        Assert.True(Button(cut, "Send").HasAttribute("disabled"));

        Value(cut).Input("The network is wrong");
        Assert.False(Button(cut, "Send").HasAttribute("disabled"));
    }

    [Fact]
    public void A_long_current_value_is_cut_short_where_it_is_shown_but_not_in_the_box()
    {
        var summary = new string('a', 250);
        var cut = Opened(Render<SuggestCorrection>(p => p
            .Add(x => x.ShowId, Show)
            .Add(x => x.Current, new Dictionary<string, string?> { ["show-summary"] = summary })));

        Assert.Equal($"Now: {new string('a', 200)}…", Text(cut.Find("form div.small")));
        Assert.Equal(summary, Value(cut).GetAttribute("value"));
    }

    [Fact]
    public void An_episodes_correction_is_sent_with_what_was_there_what_it_should_be_and_where_it_was_seen()
    {
        Service.On(HttpMethod.Post, CorrectionsPath, _ => Service.Json(Taken("episode-title", "Good News about Hell")));
        var cut = Opened(ForEpisode());

        Value(cut).Input("  Good News about Hell ");
        Note(cut).Change(" the title card ");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal("Thanks. A moderator will check it. Your suggestions", Text(cut.Find("p"))));
        Assert.Equal([$$"""{"showId":"{{Show}}","episodeId":"{{Episode}}","field":"episode-title","currentValue":"Good News About Hell","suggestedValue":"Good News about Hell","note":"the title card","context":"Severance \u00B7 S01E01"}"""],
            Service.Sent(HttpMethod.Post, CorrectionsPath));
        Assert.Equal("corrections", cut.Find("p a").GetAttribute("href"));
        Assert.Empty(cut.FindAll("form"));
        Assert.Empty(cut.FindAll("button"));
    }

    [Fact]
    public void A_shows_correction_is_sent_with_no_episode_and_an_empty_note_as_none()
    {
        Service.On(HttpMethod.Post, CorrectionsPath, _ => Service.Json(Taken("other", "It moved to another network")));
        var cut = Opened(ForShow());

        cut.Find("select").Change("other");
        Value(cut).Input("It moved to another network");
        Note(cut).Change("  ");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Single(Service.Sent(HttpMethod.Post, CorrectionsPath)));
        Assert.Equal($$"""{"showId":"{{Show}}","episodeId":null,"field":"other","currentValue":null,"suggestedValue":"It moved to another network","note":null,"context":"Severance"}""",
            Service.Sent(HttpMethod.Post, CorrectionsPath)[0]);
    }

    [Fact]
    public void A_date_picked_is_what_is_sent()
    {
        Service.On(HttpMethod.Post, CorrectionsPath, _ => Service.Json(Taken("episode-airdate", "2022-02-17")));
        var cut = Opened(ForEpisode());

        cut.Find("select").Change("episode-airdate");
        Value(cut).Input("2022-02-17");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Single(Service.Sent(HttpMethod.Post, CorrectionsPath)));
        Assert.Contains("\"field\":\"episode-airdate\",\"currentValue\":\"2022-02-18\",\"suggestedValue\":\"2022-02-17\"", Service.Sent(HttpMethod.Post, CorrectionsPath)[0], StringComparison.Ordinal);
    }

    [Fact]
    public void A_correction_sent_after_corrections_were_switched_off_says_so_and_is_not_thanked_for()
    {
        Service.Fails(HttpMethod.Post, CorrectionsPath, HttpStatusCode.NotFound);
        var cut = Opened(ForShow());

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal(["Corrections aren't being taken right now."], Alerts(cut)));
        Assert.Empty(cut.FindAll("p"));
        // The form stays, with what was written.
        Assert.Equal(ShowNow["show-summary"], Value(cut).GetAttribute("value"));
    }

    [Fact]
    public void A_correction_the_service_fails_says_so_keeps_what_was_written_and_can_be_sent_again()
    {
        Service.Fails(HttpMethod.Post, CorrectionsPath);
        var cut = Opened(ForEpisode());
        Value(cut).Input("Good News about Hell");

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal([Failed], Alerts(cut)));
        Assert.Equal("Good News about Hell", Value(cut).GetAttribute("value"));
        Assert.False(Button(cut, "Send").HasAttribute("disabled"));

        Service.On(HttpMethod.Post, CorrectionsPath, _ => Service.Json(Taken("episode-title", "Good News about Hell")));
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal("Thanks. A moderator will check it. Your suggestions", Text(cut.Find("p"))));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void A_correction_the_service_refuses_says_why()
    {
        Service.On(HttpMethod.Post, CorrectionsPath, _ => new HttpResponseMessage(HttpStatusCode.Conflict)
        {
            Content = new StringContent("""{"detail":"You've already suggested that."}""")
        });
        var cut = Opened(ForShow());

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal(["You've already suggested that."], Alerts(cut)));
    }

    [Fact]
    public void A_correction_sent_after_the_session_ended_says_to_sign_in_again()
    {
        Service.Fails(HttpMethod.Post, CorrectionsPath, HttpStatusCode.Unauthorized);
        var cut = Opened(ForShow());

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal(["Your session has ended. Please sign in again."], Alerts(cut)));
    }

    [Fact]
    public void Cancel_closes_the_form_and_opening_it_again_starts_afresh()
    {
        var cut = Opened(ForEpisode());
        cut.Find("select").Change("episode-runtime");
        Value(cut).Input("61");

        Button(cut, "Cancel").Click();

        Assert.Equal(["Something wrong here? Suggest a correction"], Texts(cut, "button"));
        Assert.Empty(Service.Calls);

        cut.Find("button").Click();

        Assert.Equal("episode-title", cut.Find("select").GetAttribute("value"));
        Assert.Equal("Good News About Hell", Value(cut).GetAttribute("value"));
    }

    [Fact]
    public void A_failure_is_not_still_said_when_the_form_is_closed_and_opened_again()
    {
        Service.Fails(HttpMethod.Post, CorrectionsPath);
        var cut = Opened(ForShow());
        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Single(Alerts(cut)));

        Button(cut, "Cancel").Click();
        cut.Find("button").Click();

        Assert.Empty(Alerts(cut));
    }
}
