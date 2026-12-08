using System.Net;
using AngleSharp.Dom;
using Bunit;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Call it: a member's calls of what a season will rate, how each came out against the forecast model, their record
/// against it, and the shows they follow to call next. The call itself is made in the panel on a show's page, which
/// is read here on its own.
/// </summary>
public class CallsPageTests : PageTests
{
    private const string Path = "analytics/api/v1/me/calls";

    private static readonly Guid Show = Guid.NewGuid();

    private static readonly string CallPath = $"analytics/api/v1/shows/{Show}/call";

    private static readonly CallRecord NoRecord = new(0, null, null, 0, 0);

    private static readonly DateTimeOffset Premiere = new(2027, 3, 14, 20, 0, 0, TimeSpan.Zero);

    private static SeasonCallInfo Call(string title, string state, double rating = 8.5, double? model = 8.2, double? actual = null, bool? beat = null,
        DateTimeOffset? premieres = null, int season = 3) => new(Guid.NewGuid(), title, null, season, rating, model, actual, state, beat, premieres);

    private static SeasonCallInfo ToCall(string title, int season, DateTimeOffset? premieres = null) =>
        new(Guid.NewGuid(), title, null, season, 0, null, null, "open", null, premieres);

    /// <summary>
    /// The page, opened by a member once their calls are in or have failed.
    /// </summary>
    private IRenderedComponent<CallsPage> Open()
    {
        SignIn();
        var cut = Render<CallsPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    /// <summary>
    /// The panel on a show's page, once it has asked what there is to call.
    /// </summary>
    private IRenderedComponent<CallItPanel> OpenPanel()
    {
        SignIn();
        var cut = Render<CallItPanel>(p => p.Add(panel => panel.ShowId, Show));
        cut.WaitForAssertion(() => Assert.Contains($"GET {CallPath}", Service.Calls));
        return cut;
    }

    private static IElement Button<T>(IRenderedComponent<T> cut, string text) where T : Microsoft.AspNetCore.Components.IComponent =>
        cut.FindAll("button").Single(b => b.TextContent.Trim() == text);

    [Fact]
    public void A_visitor_is_asked_to_sign_in_and_shown_no_calls()
    {
        Service.Get(Path, new MyCalls(NoRecord, [Call("Severance", "open")], []));

        var cut = Render<CallsPage>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in to call your shows' next seasons.", cut.Markup));
        Assert.DoesNotContain("Severance", cut.Markup);
        Assert.Equal("insights", cut.Find("a").GetAttribute("href"));
    }

    [Fact]
    public void A_member_with_no_calls_and_nothing_to_call_is_told_how_to_start()
    {
        Service.Get(Path, new MyCalls(NoRecord, [], []));

        var cut = Open();

        Assert.Contains("Follow a running show, then make your call on its page.", Texts(cut, "p.muted"));
        Assert.Empty(cut.FindAll("section"));
    }

    [Fact]
    public void The_record_against_the_model_counts_the_calls_scored_both_average_misses_and_the_calls_won_and_lost()
    {
        Service.Get(Path, new MyCalls(new CallRecord(4, 0.312, 0.4, 3, 1), [Call("Severance", "scored", actual: 8.6, beat: true)], []));

        var cut = Open();

        Assert.Equal("You against the model", Text(cut.Find("section h2")));
        Assert.Equal(["4 calls scored", "±0.31 your average miss", "±0.40 the model's", "3–1 calls won against it"], Texts(cut, ".service-total > div"));
    }

    [Fact]
    public void One_call_scored_is_a_call_and_a_miss_not_known_is_left_out()
    {
        Service.Get(Path, new MyCalls(new CallRecord(1, 0.2, null, 0, 0), [Call("Severance", "scored", model: null, actual: 8.7)], []));

        var cut = Open();

        Assert.Equal(["1 call scored", "±0.20 your average miss", "0–0 calls won against it"], Texts(cut, ".service-total > div"));
    }

    [Fact]
    public void With_nothing_scored_yet_there_is_no_record()
    {
        Service.Get(Path, new MyCalls(NoRecord, [Call("Severance", "open")], []));

        var cut = Open();

        Assert.DoesNotContain("You against the model", cut.Markup);
        Assert.Equal(["Your calls"], Texts(cut, "section h2"));
    }

    [Fact]
    public void A_scored_call_says_what_the_season_rated_how_far_off_the_call_was_and_who_was_closer()
    {
        var won = Call("Severance", "scored", rating: 8.5, model: 8.2, actual: 8.62, beat: true);
        Service.Get(Path, new MyCalls(new CallRecord(4, 0.3, 0.4, 1, 1),
        [
            won,
            Call("The Bear", "scored", rating: 9.0, model: 8.4, actual: 8.3, beat: false, season: 4),
            Call("Andor", "scored", rating: 8.0, model: 8.4, actual: 8.2, beat: null, season: 2),
            Call("Slow Horses", "scored", rating: 8.4, model: null, actual: 8.4, beat: null, season: 5)
        ], []));

        var cut = Open();

        Assert.Equal(
        [
            "Severance Season 3 rated 8.62: you called 8.5 (off by 0.12), the model 8.2. You beat the model.",
            "The Bear Season 4 rated 8.30: you called 9.0 (off by 0.70), the model 8.4. The model was closer.",
            "Andor Season 2 rated 8.20: you called 8.0 (off by 0.20), the model 8.4. A tie with the model.",
            "Slow Horses Season 5 rated 8.40: you called 8.4 (off by 0.00)."
        ], Texts(cut, ".call-list li"));
        Assert.Equal($"shows/{won.ShowId}", cut.Find(".call-list a").GetAttribute("href"));
    }

    [Fact]
    public void A_call_on_a_season_now_airing_says_it_is_scored_when_its_over()
    {
        Service.Get(Path, new MyCalls(NoRecord, [Call("Severance", "airing", premieres: DateTimeOffset.UtcNow.AddDays(-9)), Call("The Bear", "airing", model: null)], []));

        var cut = Open();

        Assert.Equal(
        [
            "Severance Season 3 is airing: you called 8.5, the model 8.2. Scored when it's over.",
            "The Bear Season 3 is airing: you called 8.5. Scored when it's over."
        ], Texts(cut, ".call-list li"));
    }

    [Fact]
    public void An_open_call_says_when_it_locks_or_that_there_is_no_premiere_date_yet()
    {
        Service.Get(Path, new MyCalls(NoRecord, [Call("Severance", "open", premieres: Premiere), Call("The Bear", "open", model: null)], []));

        var cut = Open();

        Assert.Equal(
        [
            "Severance Season 3: you called 8.5, the model 8.2. Locks 14 Mar.",
            "The Bear Season 3: you called 8.5. No premiere date yet."
        ], Texts(cut, ".call-list li"));
    }

    [Fact]
    public void Shows_to_call_next_say_which_season_and_when_it_premieres_and_link_to_the_show()
    {
        var severance = ToCall("Severance", 3, Premiere);
        Service.Get(Path, new MyCalls(NoRecord, [], [severance, ToCall("The Bear", 5)]));

        var cut = Open();

        Assert.Equal(["Shows you follow, to call next"], Texts(cut, "section h2"));
        Assert.Equal(["Severance · season 3, premieres 14 Mar 2027", "The Bear · season 5, no date yet"], Texts(cut, "section li"));
        Assert.Equal($"shows/{severance.ShowId}", cut.Find("section li a").GetAttribute("href"));
        Assert.DoesNotContain("Follow a running show", cut.Markup);
    }

    [Fact]
    public void With_calls_made_and_nothing_left_to_call_there_is_no_word_on_how_to_start()
    {
        Service.Get(Path, new MyCalls(NoRecord, [Call("Severance", "open")], []));

        var cut = Open();

        Assert.DoesNotContain("Follow a running show", cut.Markup);
        Assert.DoesNotContain("to call next", cut.Markup);
    }

    [Fact]
    public void A_premiere_is_given_on_the_members_own_day()
    {
        // 20:00 UTC on the 14th is the morning of the 15th in Auckland.
        Service.Get("identity/api/v1/profile", new Profile("ann", "Ann", null, null, "Pacific/Auckland", "NZ", "en"));
        Service.Get(Path, new MyCalls(NoRecord, [Call("Severance", "open", premieres: Premiere)], [ToCall("The Bear", 5, Premiere)]));

        var cut = Open();

        Assert.Contains("Locks 15 Mar.", Text(cut.Find(".call-list li")));
        Assert.Contains("premieres 15 Mar 2027", cut.Markup);
    }

    [Fact]
    public void Calls_that_cant_be_read_say_so_and_trying_again_reads_them()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        var alert = cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll("section"));

        Service.Get(Path, new MyCalls(NoRecord, [Call("Severance", "open")], []));
        alert.QuerySelector("button")!.Click();

        cut.WaitForElement(".call-list");
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Equal(2, Service.Queries(Path).Count);
    }

    [Fact]
    public void Calls_the_service_has_no_answer_for_say_so_and_stop_loading()
    {
        // Nothing answers: the client reads the 404 as no calls at all.
        SignIn();
        var cut = Render<CallsPage>();
        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));

        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        Assert.NotEmpty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void The_panel_is_left_out_of_a_show_with_no_season_to_call_and_no_calls_made()
    {
        Service.Get(CallPath, new ShowCall(null, null, null, null, null, []));

        var cut = OpenPanel();

        Assert.Equal("", cut.Markup.Trim());
    }

    [Fact]
    public void The_panel_is_left_out_when_the_call_cant_be_read()
    {
        Service.Fails(HttpMethod.Get, CallPath);

        var cut = OpenPanel();

        Assert.Equal("", cut.Markup.Trim());
    }

    [Fact]
    public void A_season_not_yet_called_is_asked_about_with_a_slider_at_eight_and_when_it_locks()
    {
        Service.Get(CallPath, new ShowCall(3, Premiere, null, null, null, []));

        var cut = OpenPanel();

        cut.WaitForElement(".call-it");
        Assert.StartsWith("What will season 3 rate on TVmaze?", Text(cut.Find(".call-it > p")), StringComparison.Ordinal);
        var slider = cut.Find("input[type=range]");
        Assert.Equal("Your call for season 3", slider.GetAttribute("aria-label"));
        Assert.Equal("8", slider.GetAttribute("value"));
        Assert.Equal("8.0", cut.Find(".call-value").TextContent);
        Assert.Equal(["Call it"], Texts(cut, "button"));
        Assert.Equal("Locks when it premieres on 14 March 2027.", Text(cut.Find("p.muted.small")));
        // The model's and everyone's calls are kept back until the member has made theirs.
        Assert.DoesNotContain("the model", cut.Markup);
    }

    [Fact]
    public void A_season_with_no_premiere_date_locks_when_one_airs()
    {
        Service.Get(CallPath, new ShowCall(3, null, null, null, null, []));

        var cut = OpenPanel();

        Assert.Equal("No premiere date yet; it locks when one airs.", Text(cut.WaitForElement("p.muted.small")));
    }

    [Fact]
    public void Calling_sends_the_rating_on_the_slider_and_shows_the_call_beside_the_models_and_everyones()
    {
        Service.Get(CallPath, new ShowCall(3, Premiere, null, null, null, []));
        Service.On(HttpMethod.Put, CallPath, _ => Service.Json(new ShowCall(3, Premiere, 8.7, new CallRange(8.2, 7.9, 8.5), new CrowdCall(8.4, 12), [])));
        var cut = OpenPanel();

        cut.WaitForElement("input[type=range]").Input("8.7");
        Assert.Equal("8.7", cut.Find(".call-value").TextContent);
        Button(cut, "Call it").Click();

        cut.WaitForAssertion(() => Assert.Equal("Your call for season 3: 8.7 · the model says 8.2 (7.9 to 8.5) · everyone: 8.4 from 12 calls", Text(cut.Find(".call-it > p"))));
        Assert.Equal(["""{"rating":8.7}"""], Service.Sent(HttpMethod.Put, CallPath));
        Assert.Empty(cut.FindAll("input[type=range]"));
        Assert.Equal(["Change", "Take back"], Texts(cut, "button"));
    }

    [Fact]
    public void A_call_already_made_is_shown_without_the_model_or_everyone_when_neither_is_known()
    {
        Service.Get(CallPath, new ShowCall(3, null, 8.5, null, null, []));

        var cut = OpenPanel();

        Assert.Equal("Your call for season 3: 8.5", Text(cut.WaitForElement(".call-it > p")));
        Assert.Contains("No premiere date yet; it locks when one airs.", Text(cut.Find(".call-it > p.small")));
    }

    [Fact]
    public void Changing_a_call_brings_the_slider_back_at_the_call_and_saving_sends_the_new_one()
    {
        Service.Get(CallPath, new ShowCall(3, Premiere, 8.5, new CallRange(8.2, 7.9, 8.5), null, []));
        Service.On(HttpMethod.Put, CallPath, _ => Service.Json(new ShowCall(3, Premiere, 9.1, new CallRange(8.2, 7.9, 8.5), null, [])));
        var cut = OpenPanel();

        Button(cut, "Change").Click();

        Assert.Equal("8.5", cut.Find("input[type=range]").GetAttribute("value"));
        Assert.Equal(["Save", "Cancel"], Texts(cut, "button"));

        cut.Find("input[type=range]").Input("9.1");
        Button(cut, "Save").Click();

        cut.WaitForAssertion(() => Assert.StartsWith("Your call for season 3: 9.1", Text(cut.Find(".call-it > p")), StringComparison.Ordinal));
        Assert.Equal(["""{"rating":9.1}"""], Service.Sent(HttpMethod.Put, CallPath));
    }

    [Fact]
    public void Cancelling_a_change_keeps_the_call_and_sends_nothing()
    {
        Service.Get(CallPath, new ShowCall(3, Premiere, 8.5, null, null, []));
        var cut = OpenPanel();

        Button(cut, "Change").Click();
        cut.Find("input[type=range]").Input("9.5");
        Button(cut, "Cancel").Click();

        Assert.Equal("Your call for season 3: 8.5", Text(cut.Find(".call-it > p")));
        Assert.Empty(Service.Sent(HttpMethod.Put, CallPath));
    }

    [Fact]
    public void A_change_cancelled_is_forgotten_when_the_call_is_changed_again()
    {
        Service.Get(CallPath, new ShowCall(3, Premiere, 8.5, null, null, []));
        var cut = OpenPanel();
        Button(cut, "Change").Click();
        cut.Find("input[type=range]").Input("9.5");
        Button(cut, "Cancel").Click();

        Button(cut, "Change").Click();

        Assert.Equal("8.5", cut.Find(".call-value").TextContent);
    }

    [Fact]
    public void Taking_a_call_back_deletes_it_and_asks_for_the_call_afresh()
    {
        Service.Get(CallPath, new ShowCall(3, Premiere, 8.5, new CallRange(8.2, 7.9, 8.5), null, []));
        var cut = OpenPanel();
        cut.WaitForElement(".call-it");
        Service.Get(CallPath, new ShowCall(3, Premiere, null, null, null, []));

        Button(cut, "Take back").Click();

        cut.WaitForElement("input[type=range]");
        Assert.Contains($"DELETE {CallPath}", Service.Calls);
        Assert.Equal("8.0", cut.Find(".call-value").TextContent);
        Assert.Equal(["Call it"], Texts(cut, "button"));
        Assert.DoesNotContain("the model says", cut.Markup);
    }

    [Fact]
    public void A_call_taken_back_is_gone_even_when_the_call_cant_be_read_afterwards()
    {
        Service.Get(CallPath, new ShowCall(3, Premiere, 8.5, new CallRange(8.2, 7.9, 8.5), null, []));
        var cut = OpenPanel();
        cut.WaitForElement(".call-it");
        Service.Fails(HttpMethod.Get, CallPath);

        Button(cut, "Take back").Click();

        cut.WaitForElement("input[type=range]");
        Assert.Contains($"DELETE {CallPath}", Service.Calls);
        Assert.StartsWith("What will season 3 rate", Text(cut.Find(".call-it > p")), StringComparison.Ordinal);
        Assert.DoesNotContain("the model says", cut.Markup);
        Assert.Equal("8.0", cut.Find(".call-value").TextContent);
        Assert.Equal(["Call it"], Texts(cut, "button"));
    }

    [Fact]
    public void A_call_that_cant_be_taken_back_says_so_and_stays()
    {
        Service.Get(CallPath, new ShowCall(3, Premiere, 8.5, null, null, []));
        Service.On(HttpMethod.Delete, CallPath, _ => StandInProblem("The season has premiered: the call is locked."));
        var cut = OpenPanel();

        Button(cut, "Take back").Click();

        Assert.Equal("The season has premiered: the call is locked.", Text(cut.WaitForElement("[role=alert]")));
        Assert.StartsWith("Your call for season 3: 8.5", Text(cut.Find(".call-it > p")), StringComparison.Ordinal);
    }

    [Fact]
    public void A_call_that_cant_be_saved_says_so_and_can_be_made_again()
    {
        Service.Get(CallPath, new ShowCall(3, Premiere, null, null, null, []));
        Service.Fails(HttpMethod.Put, CallPath);
        var cut = OpenPanel();
        cut.WaitForElement("input[type=range]").Input("8.7");

        Button(cut, "Call it").Click();

        cut.WaitForElement("[role=alert]");
        Assert.Equal("8.7", cut.Find(".call-value").TextContent);
        Assert.False(Button(cut, "Call it").HasAttribute("disabled"));

        Service.On(HttpMethod.Put, CallPath, _ => Service.Json(new ShowCall(3, Premiere, 8.7, null, null, [])));
        Button(cut, "Call it").Click();

        cut.WaitForAssertion(() => Assert.Equal("Your call for season 3: 8.7", Text(cut.Find(".call-it > p"))));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void Past_calls_on_the_show_are_listed_under_the_one_to_make()
    {
        Service.Get(CallPath, new ShowCall(3, Premiere, null, null, null,
            [Call("Severance", "scored", rating: 8.5, model: 8.2, actual: 8.62, beat: true, season: 2), Call("Severance", "scored", rating: 8.0, model: 8.4, actual: 8.5, beat: false, season: 1)]));

        var cut = OpenPanel();

        cut.WaitForElement(".call-it");
        Assert.Equal(
        [
            "Season 2 rated 8.62: you called 8.5 (off by 0.12), the model 8.2. You beat the model.",
            "Season 1 rated 8.50: you called 8.0 (off by 0.50), the model 8.4. The model was closer."
        ], Texts(cut, ".call-it > p.small").TakeLast(2));
    }

    [Fact]
    public void A_show_with_only_past_calls_lists_them_and_asks_for_none()
    {
        Service.Get(CallPath, new ShowCall(null, null, null, null, null, [Call("Severance", "airing", season: 2)]));

        var cut = OpenPanel();

        Assert.Equal(["Season 2 is airing: you called 8.5, the model 8.2. Scored when it's over."], Texts(cut, ".call-it p"));
        Assert.Empty(cut.FindAll("input, button"));
    }

    private static HttpResponseMessage StandInProblem(string detail) =>
        TvTracker.Tests.StandInHttp.Json($$"""{"detail":"{{detail}}"}""", HttpStatusCode.Conflict);
}
