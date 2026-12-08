using System.Net;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TvTracker;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;
using TvTracker.UI.Services;

namespace UI.UnitTests.Pages;

/// <summary>
/// Taste Match: a link one member sends a friend. The friend answers it, as a member with their own shows or as a
/// guest picking a few, and both see a score, what they share and what to watch together. Also the Match view of
/// My shows, where a match is started and the member's matches are listed.
/// </summary>
public class MatchPageTests : PageTests
{
    private const string Token = "abc123";

    private const string Path = $"analytics/api/v1/matches/{Token}", Picks = $"{Path}/picks", Accept = $"{Path}/accept", Claim = $"{Path}/claim";

    private const string Mine = "analytics/api/v1/me/matches", Trending = "catalog/api/v1/shows/trending", Suggest = "catalog/api/v1/shows/suggest";

    // The picker waits for a pause in typing before it asks, so its suggestions are waited for with room to spare.
    private static readonly TimeSpan Typing = TimeSpan.FromSeconds(10);

    private static readonly ShowSummary Severance = Show("Severance"), Lost = Show("Lost"), Fargo = Show("Fargo"), Barry = Show("Barry");

    private static readonly MatchShow TheWire = new(Guid.NewGuid(), "The Wire", null), Andor = new(Guid.NewGuid(), "Andor", null);

    private static ShowSummary Show(string title) => new(Guid.NewGuid(), title, null, null, ShowStatus.Ended, null, []);

    private static MatchShow Named(ShowSummary show) => new(show.Id, show.Title, null);

    private static TasteMatchResult Result(int score = 82, IReadOnlyList<MatchShow>? bothLove = null, IReadOnlyList<string>? bothInto = null, MatchDifference? differ = null,
        IReadOnlyList<MatchPick>? together = null, bool loose = false) => new(score, "Finishing each other's seasons.", bothLove ?? [], bothInto ?? [], differ, together ?? [], loose);

    /// <summary>
    /// A match between Ann, who sent it, and Sam, as <paramref name="you"/> sees it ("inviter", "friend" or neither).
    /// </summary>
    private static MatchView Done(string? you = null, TasteMatchResult? result = null, string? guestKey = null, string? other = null) =>
        new(Token, "done", "Ann", "Sam", you, result ?? Result(), null, guestKey, other);

    private static MatchView Open(string? you = null, string? inviter = "Ann", IReadOnlyList<MatchShow>? nameable = null, int min = 3, int max = 8) =>
        new(Token, "open", inviter, null, you, null, nameable, null, null, min, max);

    private NavigationManager Address => Services.GetRequiredService<NavigationManager>();

    /// <summary>
    /// The link's page once the match is in or has failed, with the key a guest brings back from signing in when given.
    /// </summary>
    private IRenderedComponent<MatchPage> Visit(MatchView? match = null, string? key = null)
    {
        if (match is not null)
        {
            Service.Get(Path, match);
        }
        Address.NavigateTo(key is null ? $"match/{Token}" : $"match/{Token}?key={key}");
        var cut = Render<MatchPage>(p => p.Add(x => x.Token, Token));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    private static IElement? Button(IRenderedComponent<IComponent> cut, string text) => cut.FindAll("button").SingleOrDefault(b => Text(b) == text);

    private static IElement? Link(IRenderedComponent<IComponent> cut, string text) => cut.FindAll("a").SingleOrDefault(a => Text(a) == text);

    private static List<string> Tapped(IRenderedComponent<IComponent> cut) =>
        [.. cut.FindAll(".match-tap").Where(b => b.GetAttribute("aria-pressed") == "true").Select(b => Text(b.QuerySelector(".show-card-title")!))];

    private static List<string> Chosen(IRenderedComponent<IComponent> cut) => [.. cut.FindAll("[aria-label='Your picks'] button").Select(Text)];

    /// <summary>
    /// The queries the changes to <paramref name="path"/> came with, each without its "?".
    /// </summary>
    private List<string> Changed(HttpMethod method, string path) =>
        [.. Service.Http.Requests.Where(r => r.Method == method && $"{r.Url.Host.Split('.')[0]}{r.Url.AbsolutePath}" == path).Select(r => r.Url.Query.TrimStart('?'))];

    // ---- A link that isn't a match any more, or can't be read.

    [Fact]
    public void A_link_that_has_expired_or_was_deleted_says_so_and_offers_to_start_one()
    {
        // Nothing answers: the client reads the 404 as no match.
        var cut = Visit();

        Assert.Contains("This match is no longer open: the link has expired or the match was deleted.", cut.Markup);
        Assert.Equal("shows?view=match", Link(cut, "Start one of your own")!.GetAttribute("href"));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_match_that_cant_be_loaded_says_so_and_not_that_the_link_has_expired()
    {
        Service.Fails(HttpMethod.Get, Path);

        var cut = Visit();

        Assert.Contains("Something went wrong on our side. Please try again.", cut.Find("[role=alert]").TextContent);
        Assert.DoesNotContain("no longer open", cut.Markup);

        Service.Get(Path, Done());
        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Equal("82% match", Text(cut.Find(".match-score"))));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void Without_a_connection_it_says_so()
    {
        Service.Unreachable = true;

        var cut = Visit();

        Assert.Contains("Can't connect right now. Check your connection.", cut.Find("[role=alert]").TextContent);
    }

    // ---- The result.

    [Fact]
    public void A_result_names_the_two_gives_the_score_and_what_they_share_differ_on_and_could_watch_together()
    {
        var both = new MatchPick(Guid.NewGuid(), "Dark", null, ["Mystery"], ["Sci-Fi", "Thriller"], ["Drama"]);
        var result = Result(82, [TheWire, Andor], ["Crime", "Drama"], new MatchDifference("Comedy", "Sci-Fi"), [both]);

        var cut = Visit(Done(result: result));

        Assert.Equal("Ann × Sam", Text(cut.Find(".match-names")));
        Assert.Equal("82% match", Text(cut.Find(".match-score")));
        Assert.Equal("Finishing each other's seasons.", cut.Find(".match-line").TextContent);
        Assert.Equal(["You both love", "Watch together"], cut.FindAll("h2").Select(h => h.TextContent));
        var cards = cut.FindAll("a.show-card");
        Assert.Equal(["The Wire", "Andor", "Dark"], cards.Select(c => c.QuerySelector(".show-card-title")!.TextContent));
        // A show found here and followed counts as the match's; the shows the two already love aren't found here.
        Assert.Equal([$"shows/{TheWire.ShowId}", $"shows/{Andor.ShowId}", $"shows/{both.ShowId}?from=match"], cards.Select(c => c.GetAttribute("href")));
        Assert.Contains("You're both into crime, drama.", Text(cut.Find(".match-result ~ .panel")));
        Assert.Contains("Ann brings the comedy; Sam brings the sci-fi.", Text(cut.Find(".match-result ~ .panel")));
        Assert.Equal("Mystery from Ann · Sci-Fi, Thriller from Sam", cards[2].QuerySelector(".muted.small")!.TextContent);
        Assert.DoesNotContain("Not much overlap", cut.Markup);
    }

    [Fact]
    public void The_inviter_is_you_in_what_their_result_says()
    {
        SignIn();
        var pick = new MatchPick(Guid.NewGuid(), "Dark", null, ["Mystery"], ["Sci-Fi"], []);

        var cut = Visit(Done("inviter", Result(differ: new MatchDifference("Comedy", "Sci-Fi"), together: [pick])));

        Assert.Equal("You × Sam", Text(cut.Find(".match-names")));
        Assert.Contains("You bring the comedy; Sam brings the sci-fi.", cut.Markup);
        Assert.Equal("Mystery from you · Sci-Fi from Sam", cut.Find("a.show-card .muted.small").TextContent);
    }

    [Fact]
    public void The_friend_is_you_in_what_their_result_says()
    {
        SignIn();
        var pick = new MatchPick(Guid.NewGuid(), "Dark", null, ["Mystery"], ["Sci-Fi"], []);

        var cut = Visit(Done("friend", Result(differ: new MatchDifference("Comedy", "Sci-Fi"), together: [pick])));

        Assert.Equal("Ann × You", Text(cut.Find(".match-names")));
        Assert.Contains("Ann brings the comedy; you bring the sci-fi.", cut.Markup);
        Assert.Equal("Mystery from Ann · Sci-Fi from you", cut.Find("a.show-card .muted.small").TextContent);
    }

    [Fact]
    public void Two_who_gave_no_names_are_your_friend_and_a_friend()
    {
        var cut = Visit(Done() with { InviterName = null, FriendName = null });

        Assert.Equal("Your friend × A friend", Text(cut.Find(".match-names")));
    }

    [Fact]
    public void A_result_with_nothing_shared_leaves_those_parts_out()
    {
        var cut = Visit(Done(result: Result(12)));

        Assert.Equal("12% match", Text(cut.Find(".match-score")));
        Assert.Empty(cut.FindAll("h2"));
        Assert.Empty(cut.FindAll("a.show-card"));
        Assert.DoesNotContain("both into", cut.Markup);
        Assert.DoesNotContain("brings the", cut.Markup);
    }

    [Fact]
    public void Suggestions_from_little_overlap_are_called_the_middle_ground_and_one_from_what_both_like_says_so()
    {
        var shared = new MatchPick(Guid.NewGuid(), "Dark", null, [], [], ["Drama", "Mystery"]);
        var plain = new MatchPick(Guid.NewGuid(), "Fleabag", null, [], [], []);

        var cut = Visit(Done(result: Result(together: [shared, plain], loose: true)));

        Assert.Equal("Not much overlap, so these are the middle ground.", cut.Find(".notice").TextContent);
        var cards = cut.FindAll("a.show-card");
        Assert.Equal("Drama, Mystery, like both", cards[0].QuerySelector(".muted.small")!.TextContent);
        Assert.Null(cards[1].QuerySelector(".muted.small"));
    }

    [Fact]
    public void A_result_comes_with_its_picture_from_the_site_and_one_to_save_for_stories()
    {
        var cut = Visit(Done());

        var picture = cut.Find(".match-card img");
        Assert.Equal("https://tv.example/match/abc123/card.png?size=link", picture.GetAttribute("src"));
        Assert.Equal("82% TV taste match", picture.GetAttribute("alt"));
        var story = Link(cut, "Save the picture for stories")!;
        Assert.Equal("https://tv.example/match/abc123/card.png?size=story", story.GetAttribute("href"));
        Assert.Equal("taste-match.png", story.GetAttribute("download"));
        Assert.Equal("shows?view=match", Link(cut, "Match with someone else")!.GetAttribute("href"));
    }

    [Fact]
    public void Sharing_a_result_gives_its_score_and_the_links_public_address()
    {
        Device.Shares = true;
        var cut = Visit(Done());

        Button(cut, "Share this match")!.Click();

        cut.WaitForAssertion(() => Assert.NotNull(Button(cut, "Copied")));
        Assert.Equal(("82% TV taste match on Couch Club", "https://tv.example/match/abc123"), Assert.Single(Device.Shared));
    }

    [Fact]
    public void A_result_that_couldnt_be_shared_isnt_said_to_be_copied()
    {
        // The stand-in device shares nothing.
        var cut = Visit(Done());

        Button(cut, "Share this match")!.Click();

        Assert.NotNull(Button(cut, "Share this match"));
        Assert.Null(Button(cut, "Copied"));
    }

    [Fact]
    public void A_passer_by_cant_delete_the_match_and_is_offered_an_account_that_comes_back_to_the_match_view()
    {
        var cut = Visit(Done());

        Assert.Null(Button(cut, "Delete this match"));
        Assert.Null(Button(cut, "Keep this match"));
        Assert.Equal($"account/login?returnUrl={Uri.EscapeDataString("/shows?view=match")}", Link(cut, "Make an account")!.GetAttribute("href"));
        Assert.DoesNotContain("come with you", cut.Markup);
    }

    [Fact]
    public void A_member_of_the_match_can_delete_it_and_goes_back_to_their_matches()
    {
        SignIn();
        var cut = Visit(Done("inviter"));
        Assert.Null(Link(cut, "Make an account"));

        Button(cut, "Delete this match")!.Click();

        cut.WaitForAssertion(() => Assert.EndsWith("/shows?view=match", Address.Uri, StringComparison.Ordinal));
        Assert.Equal([""], Changed(HttpMethod.Delete, Path));
    }

    [Fact]
    public void A_delete_that_fails_says_so_and_leaves_the_match_where_it_is()
    {
        SignIn();
        var cut = Visit(Done("inviter"));
        Service.Fails(HttpMethod.Delete, Path);

        Button(cut, "Delete this match")!.Click();

        cut.WaitForElement("[role=alert]");
        Assert.EndsWith($"/match/{Token}", Address.Uri, StringComparison.Ordinal);
        Assert.Equal("You × Sam", Text(cut.Find(".match-names")));
    }

    [Fact]
    public void A_member_matched_with_another_member_can_plan_an_evening_with_them_where_that_is_on()
    {
        SignIn();
        FlagsOn.Add(FeatureFlags.TonightTogether);

        var cut = Visit(Done("inviter", other: "sam/1"));

        cut.WaitForAssertion(() => Assert.Equal("tonight?with=sam%2F1", Link(cut, "Plan an evening together")!.GetAttribute("href")));
    }

    [Fact]
    public void No_evening_is_offered_with_a_guest_or_where_planning_together_is_off()
    {
        SignIn();
        var off = Visit(Done("inviter", other: "sam"));
        Assert.Null(Link(off, "Plan an evening together"));

        FlagsOn.Add(FeatureFlags.TonightTogether);
        var guest = Visit(Done("inviter"));
        Assert.Null(Link(guest, "Plan an evening together"));
    }

    // ---- The inviter, waiting.

    [Fact]
    public void The_inviter_of_a_match_not_yet_answered_waits_with_the_link_to_send()
    {
        SignIn();

        var cut = Visit(Open("inviter"));

        Assert.Equal("Waiting for your friend", cut.Find("h1").TextContent);
        Assert.Contains("The result appears here as soon as they've answered.", cut.Markup);
        var link = cut.Find("input[aria-label='Your match link']");
        Assert.Equal("https://tv.example/match/abc123", link.GetAttribute("value"));
        Assert.True(link.HasAttribute("readonly"));
        // Their own shows are used: nothing to pick from is asked for.
        Assert.DoesNotContain($"GET {Trending}", Service.Calls);
    }

    [Fact]
    public void Sharing_the_link_of_a_waiting_match_invites_and_says_it_was_copied()
    {
        SignIn();
        Device.Shares = true;
        var cut = Visit(Open("inviter"));

        Button(cut, "Share link")!.Click();

        cut.WaitForAssertion(() => Assert.NotNull(Button(cut, "Copied")));
        Assert.Equal(("Match your TV taste with mine on Couch Club", "https://tv.example/match/abc123"), Assert.Single(Device.Shared));
    }

    [Fact]
    public void Cancelling_a_waiting_match_deletes_it_and_goes_back_to_the_members_matches()
    {
        SignIn();
        var cut = Visit(Open("inviter"));

        Button(cut, "Cancel this match")!.Click();

        cut.WaitForAssertion(() => Assert.EndsWith("/shows?view=match", Address.Uri, StringComparison.Ordinal));
        Assert.Contains($"DELETE {Path}", Service.Calls);
    }

    // ---- A member answering.

    [Fact]
    public void A_member_sent_a_link_is_asked_to_use_their_own_shows_and_may_keep_some_from_being_named()
    {
        SignIn("sam");
        var cut = Visit(Open(nameable: [TheWire, Andor]));
        Assert.Equal("Ann wants to match TV taste with you", cut.Find("h1").TextContent);
        Assert.Equal(["The Wire", "Andor"], cut.FindAll(".match-nameable label").Select(Text));
        Assert.All(cut.FindAll(".match-nameable input"), box => Assert.True(box.HasAttribute("checked")));
        Service.On(HttpMethod.Post, Accept, _ => Service.Json(Done("friend")));

        cut.FindAll(".match-nameable input")[1].Change(false);
        Button(cut, "See your match")!.Click();

        cut.WaitForAssertion(() => Assert.Equal("Ann × You", Text(cut.Find(".match-names"))));
        Assert.Equal($$"""{"unnamed":["{{Andor.ShowId}}"]}""", Assert.Single(Service.Sent(HttpMethod.Post, Accept)));
        Assert.DoesNotContain($"GET {Trending}", Service.Calls);
    }

    [Fact]
    public void A_show_unticked_and_ticked_again_may_be_named_and_a_member_with_none_to_name_is_shown_no_list()
    {
        SignIn("sam");
        var cut = Visit(Open(inviter: null, nameable: [TheWire]));
        Assert.Equal("Your friend wants to match TV taste with you", cut.Find("h1").TextContent);

        cut.Find(".match-nameable input").Change(false);
        cut.Find(".match-nameable input").Change(true);
        Button(cut, "See your match")!.Click();

        cut.WaitForAssertion(() => Assert.Equal("""{"unnamed":[]}""", Assert.Single(Service.Sent(HttpMethod.Post, Accept))));

        var bare = Visit(Open());
        Assert.Empty(bare.FindAll(".match-nameable"));
        Assert.DoesNotContain("The result only names shows you both love", bare.Markup);
    }

    [Fact]
    public void An_answer_the_service_gives_nothing_back_for_shows_the_match_as_it_now_is()
    {
        SignIn("sam");
        var cut = Visit(Open());
        // Someone else answered first, and the match is theirs now.
        Service.Fails(HttpMethod.Post, Accept, HttpStatusCode.NotFound);
        Service.Get(Path, Done());

        Button(cut, "See your match")!.Click();

        cut.WaitForAssertion(() => Assert.Equal("Ann × Sam", Text(cut.Find(".match-names"))));
    }

    [Fact]
    public void A_members_answer_that_fails_says_why_and_can_be_given_again()
    {
        SignIn("sam");
        var cut = Visit(Open());
        Service.On(HttpMethod.Post, Accept, _ => StandIn("""{"detail":"Rate or follow a few shows first."}""", HttpStatusCode.Conflict));

        Button(cut, "See your match")!.Click();

        cut.WaitForAssertion(() => Assert.Equal("Rate or follow a few shows first.", cut.Find("[role=alert] span").TextContent));
        Assert.False(Button(cut, "See your match")!.HasAttribute("disabled"));

        Service.On(HttpMethod.Post, Accept, _ => Service.Json(Done("friend")));
        Button(cut, "See your match")!.Click();

        cut.WaitForAssertion(() => Assert.Equal("Ann × You", Text(cut.Find(".match-names"))));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    private static HttpResponseMessage StandIn(string json, HttpStatusCode status) => TvTracker.Tests.StandInHttp.Json(json, status);

    // ---- A guest answering.

    [Fact]
    public void A_guest_is_asked_for_shows_they_love_with_popular_ones_to_tap_and_cant_answer_until_enough_are_picked()
    {
        Service.Get(Trending, new[] { Severance, Lost, Fargo, Barry });

        var cut = Visit(Open());

        Assert.Equal("Ann wants to match TV taste with you", cut.Find("h1").TextContent);
        Assert.Contains("Pick 3 or more shows you love. No account needed.", cut.Markup);
        Assert.Equal("Or tap the ones you love", cut.Find("h2").TextContent);
        Assert.Equal(["Severance", "Lost", "Fargo", "Barry"], cut.FindAll(".match-tap .show-card-title").Select(Text));
        Assert.All(cut.FindAll(".match-tap"), tap => Assert.Equal("false", tap.GetAttribute("aria-pressed")));
        Assert.True(Button(cut, "Pick 3 more")!.HasAttribute("disabled"));
        Assert.Empty(cut.FindAll("[aria-label='Your picks']"));
        Assert.Equal($"account/login?returnUrl={Uri.EscapeDataString($"/match/{Token}")}", Link(cut, "Already a member? Sign in")!.GetAttribute("href"));
        Assert.Equal("Your first name", cut.Find("input[type=text]").GetAttribute("aria-label"));
    }

    [Fact]
    public void Tapping_a_show_picks_it_tapping_again_or_its_chip_takes_it_back_and_the_button_counts_down()
    {
        Service.Get(Trending, new[] { Severance, Lost, Fargo, Barry });
        var cut = Visit(Open());
        void Tap(ShowSummary show) => cut.FindAll(".match-tap").Single(b => Text(b).EndsWith(show.Title, StringComparison.Ordinal)).Click();

        Tap(Severance);
        Assert.Equal(["✓ Severance"], Tapped(cut));
        Assert.Equal(["Severance ✕"], Chosen(cut));
        Assert.True(Button(cut, "Pick 2 more")!.HasAttribute("disabled"));

        Tap(Lost);
        Assert.True(Button(cut, "Pick 1 more")!.HasAttribute("disabled"));

        Tap(Severance);
        Assert.Equal(["✓ Lost"], Tapped(cut));
        Assert.Equal(["Lost ✕"], Chosen(cut));

        Tap(Fargo);
        Tap(Barry);
        Assert.False(Button(cut, "See your match")!.HasAttribute("disabled"));

        cut.FindAll("[aria-label='Your picks'] button").Single(b => Text(b) == "Fargo ✕").Click();
        Assert.Equal(["✓ Lost", "✓ Barry"], Tapped(cut));
        Assert.True(Button(cut, "Pick 1 more")!.HasAttribute("disabled"));
    }

    [Fact]
    public void The_fewest_and_the_most_picks_are_the_ones_the_match_came_with()
    {
        Service.Get(Trending, new[] { Severance, Lost, Fargo, Barry });
        var cut = Visit(Open(min: 2, max: 3));
        Assert.Contains("Pick 2 or more shows you love.", cut.Markup);

        foreach (var index in Enumerable.Range(0, 4))
        {
            cut.FindAll(".match-tap")[index].Click();
        }

        Assert.Equal(["Severance ✕", "Lost ✕", "Fargo ✕"], Chosen(cut));
        Assert.Equal("false", cut.FindAll(".match-tap")[3].GetAttribute("aria-pressed"));
    }

    [Fact]
    public void A_show_can_be_found_by_title_and_one_already_picked_isnt_offered_again()
    {
        var cut = Visit(Open());
        Assert.Empty(cut.FindAll("h2"));
        Service.Get($"{Suggest}?q=Fargo", new[] { Fargo });

        cut.Find("input[type=search]").Input("Fargo");
        cut.WaitForElement("[role=option]", Typing).Click();

        cut.WaitForAssertion(() => Assert.Equal(["Fargo ✕"], Chosen(cut)));
        Assert.Equal("Search for a show", cut.Find("input[type=search]").GetAttribute("aria-label"));

        cut.Find("input[type=search]").Input("Fargo");
        cut.WaitForAssertion(() => Assert.Contains("You've already picked that one.", cut.Markup), Typing);
    }

    [Fact]
    public void A_guests_answer_sends_their_picks_and_name_and_the_result_is_theirs_to_delete_and_to_take_to_an_account()
    {
        Service.Get(Trending, new[] { Severance, Lost, Fargo });
        var cut = Visit(Open());
        foreach (var index in Enumerable.Range(0, 3))
        {
            cut.FindAll(".match-tap")[index].Click();
        }
        cut.Find("input[type=text]").Change("Sam");
        Service.On(HttpMethod.Post, Picks, _ => Service.Json(Done(guestKey: "k/1")));

        Button(cut, "See your match")!.Click();

        cut.WaitForAssertion(() => Assert.Equal("Ann × You", Text(cut.Find(".match-names"))));
        Assert.Equal($$"""{"showIds":["{{Severance.Id}}","{{Lost.Id}}","{{Fargo.Id}}"],"name":"Sam"}""", Assert.Single(Service.Sent(HttpMethod.Post, Picks)));
        Assert.Equal($"account/login?returnUrl={Uri.EscapeDataString($"/match/{Token}?key=k%2F1")}", Link(cut, "Make an account")!.GetAttribute("href"));
        Assert.Contains("Your match and your picks come with you.", cut.Markup);

        Button(cut, "Delete this match")!.Click();

        // The key is what lets a guest delete; with no account there is no list of matches to go back to.
        cut.WaitForAssertion(() => Assert.Equal(["key=k%2F1"], Changed(HttpMethod.Delete, Path)));
        cut.WaitForAssertion(() => Assert.Equal(Address.BaseUri, Address.Uri));
    }

    [Fact]
    public void A_guest_who_gives_no_name_sends_none()
    {
        Service.Get(Trending, new[] { Severance, Lost, Fargo });
        var cut = Visit(Open());
        foreach (var index in Enumerable.Range(0, 3))
        {
            cut.FindAll(".match-tap")[index].Click();
        }
        Service.On(HttpMethod.Post, Picks, _ => Service.Json(Done(guestKey: "k1")));

        Button(cut, "See your match")!.Click();

        cut.WaitForAssertion(() => Assert.EndsWith("\"name\":null}", Assert.Single(Service.Sent(HttpMethod.Post, Picks)), StringComparison.Ordinal));
    }

    [Fact]
    public void A_guests_answer_to_a_link_that_has_gone_shows_what_is_there_now()
    {
        Service.Get(Trending, new[] { Severance, Lost, Fargo });
        var cut = Visit(Open());
        foreach (var index in Enumerable.Range(0, 3))
        {
            cut.FindAll(".match-tap")[index].Click();
        }
        Service.Fails(HttpMethod.Post, Picks, HttpStatusCode.NotFound);
        Service.Fails(HttpMethod.Get, Path, HttpStatusCode.NotFound);

        Button(cut, "See your match")!.Click();

        cut.WaitForAssertion(() => Assert.Contains("This match is no longer open", cut.Markup));
    }

    [Fact]
    public void A_guests_answer_that_fails_says_why_keeps_their_picks_and_can_be_sent_again()
    {
        Service.Get(Trending, new[] { Severance, Lost, Fargo });
        var cut = Visit(Open());
        foreach (var index in Enumerable.Range(0, 3))
        {
            cut.FindAll(".match-tap")[index].Click();
        }
        Service.On(HttpMethod.Post, Picks, _ => StandIn("""{"errors":{"name":["That name can't be used."]}}""", HttpStatusCode.BadRequest));

        Button(cut, "See your match")!.Click();

        cut.WaitForAssertion(() => Assert.Equal("That name can't be used.", cut.Find("[role=alert] span").TextContent));
        Assert.Equal(["Severance ✕", "Lost ✕", "Fargo ✕"], Chosen(cut));
        Assert.False(Button(cut, "See your match")!.HasAttribute("disabled"));

        Service.On(HttpMethod.Post, Picks, _ => Service.Json(Done(guestKey: "k1")));
        Button(cut, "See your match")!.Click();

        cut.WaitForAssertion(() => Assert.Equal("Ann × You", Text(cut.Find(".match-names"))));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void Without_the_popular_shows_a_guest_picks_by_title_and_is_told_of_nothing_wrong()
    {
        Service.Fails(HttpMethod.Get, Trending);

        var cut = Visit(Open());

        Assert.Equal("Ann wants to match TV taste with you", cut.Find("h1").TextContent);
        Assert.NotNull(cut.Find("input[type=search]"));
        Assert.Empty(cut.FindAll(".match-tap"));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    // ---- A guest back from making an account.

    [Fact]
    public void A_guest_back_with_their_key_and_an_account_is_asked_before_the_match_is_put_on_it()
    {
        SignIn("sam");

        var cut = Visit(Done(), key: "k1");

        Assert.Contains("Is this the match you just answered?", cut.Markup);
        Assert.NotNull(Button(cut, "Keep this match"));
        // Asked, never done on arrival.
        Assert.DoesNotContain($"POST {Claim}", Service.Calls);
        Assert.Null(Button(cut, "Delete this match"));
    }

    [Fact]
    public void Keeping_isnt_offered_without_a_key_or_an_account_or_to_someone_the_match_already_names()
    {
        Assert.Null(Button(Visit(Done(), key: "k1"), "Keep this match"));

        SignIn("sam");
        Assert.Null(Button(Visit(Done()), "Keep this match"));
        Assert.Null(Button(Visit(Done("friend"), key: "k1"), "Keep this match"));
    }

    [Fact]
    public void Keeping_a_match_puts_it_on_the_account_and_offers_to_follow_the_shows_picked()
    {
        SignIn("sam");
        var cut = Visit(Done(), key: "k/1");
        Service.On(HttpMethod.Post, Claim, _ => Service.Json(new MatchClaimed(Done("friend"), [Named(Severance), Named(Lost), Named(Fargo)])));

        Button(cut, "Keep this match")!.Click();

        cut.WaitForAssertion(() => Assert.Contains("This match is now on your account.", cut.Markup));
        Assert.Equal(["key=k%2F1"], Changed(HttpMethod.Post, Claim));
        Assert.Contains("Severance, Lost, Fargo", cut.Markup);
        Assert.Null(Button(cut, "Keep this match"));
        Assert.Equal("Ann × You", Text(cut.Find(".match-names")));
        // Theirs now, as any member's match is.
        Assert.NotNull(Button(cut, "Delete this match"));

        Button(cut, "Follow all 3")!.Click();

        cut.WaitForAssertion(() => Assert.Contains("Following 3 shows.", cut.Markup));
        Assert.Equal([$"POST tracking/api/v1/follows/{Severance.Id}", $"POST tracking/api/v1/follows/{Lost.Id}", $"POST tracking/api/v1/follows/{Fargo.Id}"],
            Service.Calls.Where(c => c.StartsWith("POST tracking/", StringComparison.Ordinal)));
        Assert.Equal(["from=match"], Changed(HttpMethod.Post, $"tracking/api/v1/follows/{Lost.Id}"));
        Assert.Equal("shows", Link(cut, "See My shows")!.GetAttribute("href"));
        Assert.Null(Button(cut, "Follow all 3"));
    }

    [Fact]
    public void A_single_show_picked_is_followed_as_it()
    {
        SignIn("sam");
        var cut = Visit(Done(), key: "k1");
        Service.On(HttpMethod.Post, Claim, _ => Service.Json(new MatchClaimed(Done("friend"), [Named(Severance)])));
        Button(cut, "Keep this match")!.Click();

        cut.WaitForAssertion(() => Assert.NotNull(Button(cut, "Follow it")));
        Button(cut, "Follow it")!.Click();

        cut.WaitForAssertion(() => Assert.Contains("Following 1 show.", cut.Markup));
    }

    [Fact]
    public void Following_that_fails_part_way_says_so_and_can_be_carried_on()
    {
        SignIn("sam");
        var cut = Visit(Done(), key: "k1");
        Service.On(HttpMethod.Post, Claim, _ => Service.Json(new MatchClaimed(Done("friend"), [Named(Severance), Named(Lost)])));
        Button(cut, "Keep this match")!.Click();
        cut.WaitForAssertion(() => Assert.NotNull(Button(cut, "Follow all 2")));
        Service.Fails(HttpMethod.Post, $"tracking/api/v1/follows/{Lost.Id}");

        Button(cut, "Follow all 2")!.Click();

        cut.WaitForElement("[role=alert]");
        Assert.DoesNotContain("Following 2 shows.", cut.Markup);
        Assert.False(Button(cut, "Follow all 2")!.HasAttribute("disabled"));

        Service.On(HttpMethod.Post, $"tracking/api/v1/follows/{Lost.Id}", _ => new HttpResponseMessage(HttpStatusCode.NoContent));
        Button(cut, "Follow all 2")!.Click();

        cut.WaitForAssertion(() => Assert.Contains("Following 2 shows.", cut.Markup));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_match_that_cant_be_kept_says_why_and_stops_offering()
    {
        SignIn("sam");
        var cut = Visit(Done(), key: "wrong");
        // Already on an account, or not the key it was answered with: a 404, which the client reads as nothing.
        Service.Fails(HttpMethod.Post, Claim, HttpStatusCode.NotFound);

        Button(cut, "Keep this match")!.Click();

        cut.WaitForAssertion(() => Assert.Equal("This match can't be kept: it is already on an account, or the link isn't the one you answered from.",
            cut.Find("[role=alert] span").TextContent));
        Assert.Null(Button(cut, "Keep this match"));
        Assert.DoesNotContain("now on your account", cut.Markup);
    }

    [Fact]
    public void Keeping_that_fails_says_so_and_can_be_tried_again()
    {
        SignIn("sam");
        var cut = Visit(Done(), key: "k1");
        Service.Fails(HttpMethod.Post, Claim);

        Button(cut, "Keep this match")!.Click();

        cut.WaitForAssertion(() => Assert.Contains("Something went wrong on our side. Please try again.", cut.Find("[role=alert]").TextContent));
        Assert.NotNull(Button(cut, "Keep this match"));
    }

    [Fact]
    public void A_match_kept_with_no_picks_to_follow_still_says_it_is_on_the_account()
    {
        SignIn("sam");
        var cut = Visit(Done(), key: "k1");
        Service.On(HttpMethod.Post, Claim, _ => Service.Json(new MatchClaimed(Done("friend"), [])));

        Button(cut, "Keep this match")!.Click();

        cut.WaitForAssertion(() => Assert.Null(Button(cut, "Keep this match")));
        Assert.Contains("This match is now on your account.", cut.Markup);
    }

    // ---- From one match to another.

    [Fact]
    public void Going_to_another_match_brings_none_of_the_picks_made_for_the_last()
    {
        Service.Get(Trending, new[] { Severance, Lost, Fargo });
        var cut = Visit(Open());
        cut.FindAll(".match-tap")[0].Click();
        Assert.Equal(["Severance ✕"], Chosen(cut));
        Service.Get("analytics/api/v1/matches/other", Open(inviter: "Kim") with { Token = "other" });

        cut.Render(p => p.Add(x => x.Token, "other"));

        cut.WaitForAssertion(() => Assert.Equal("Kim wants to match TV taste with you", cut.Find("h1").TextContent));
        Assert.Empty(Chosen(cut));
        Assert.Empty(Tapped(cut));
        Assert.True(Button(cut, "Pick 3 more")!.HasAttribute("disabled"));
    }

    [Fact]
    public void A_guest_who_answered_one_match_isnt_taken_for_the_one_who_answered_the_next()
    {
        Device.Shares = true;
        Service.Get(Trending, new[] { Severance, Lost, Fargo });
        var cut = Visit(Open());
        foreach (var index in Enumerable.Range(0, 3))
        {
            cut.FindAll(".match-tap")[index].Click();
        }
        Service.On(HttpMethod.Post, Picks, _ => Service.Json(Done(guestKey: "k1")));
        Button(cut, "See your match")!.Click();
        cut.WaitForAssertion(() => Assert.NotNull(Button(cut, "Delete this match")));
        Button(cut, "Share this match")!.Click();
        cut.WaitForAssertion(() => Assert.NotNull(Button(cut, "Copied")));
        Service.Get("analytics/api/v1/matches/other", Done() with { Token = "other", InviterName = "Kim", FriendName = "Lee" });

        cut.Render(p => p.Add(x => x.Token, "other"));

        // Someone else's match: not theirs to delete or to take to an account, and not yet shared.
        cut.WaitForAssertion(() => Assert.Equal("Kim × Lee", Text(cut.Find(".match-names"))));
        Assert.Null(Button(cut, "Delete this match"));
        Assert.DoesNotContain("come with you", cut.Markup);
        Assert.NotNull(Button(cut, "Share this match"));
    }

    [Fact]
    public void A_match_kept_doesnt_stop_the_next_one_from_being_kept()
    {
        SignIn("sam");
        var cut = Visit(Done(), key: "k1");
        Service.On(HttpMethod.Post, Claim, _ => Service.Json(new MatchClaimed(Done("friend"), [Named(Severance)])));
        Button(cut, "Keep this match")!.Click();
        cut.WaitForAssertion(() => Assert.Contains("This match is now on your account.", cut.Markup));
        Service.Get("analytics/api/v1/matches/other", Done() with { Token = "other" });

        cut.Render(p => p.Add(x => x.Token, "other"));

        cut.WaitForAssertion(() => Assert.NotNull(Button(cut, "Keep this match")));
        Assert.DoesNotContain("now on your account", cut.Markup);
    }

    // ---- The Match view of My shows.

    [Fact]
    public void A_members_matches_are_listed_each_with_who_it_is_with_and_how_it_stands()
    {
        SignIn();
        var now = DateTime.UtcNow;
        Service.Get(Mine, new[]
        {
            new MyMatch("t1", "done", "inviter", "Sam", 82, now.AddDays(-9), now.AddDays(-2).AddMinutes(-5)),
            new MyMatch("t2", "done", "friend", null, 40, now.AddDays(-1).AddMinutes(-5), null),
            new MyMatch("t3", "open", "inviter", null, null, now.AddHours(-3).AddMinutes(-5), null),
            new MyMatch("t4", "open", "inviter", "Kim", null, now.AddMinutes(-20).AddSeconds(-30), null)
        });

        var cut = Render<MatchStartView>();

        cut.WaitForAssertion(() => Assert.Equal(["Sam 82% match · 2 days ago", "A friend 40% match · 1 day ago", "Waiting for a friend sent 3 h ago", "Kim sent 20 min ago"],
            cut.FindAll(".match-list a").Select(a => string.Join(" ", a.Children.Select(Text)))));
        Assert.Equal(["match/t1", "match/t2", "match/t3", "match/t4"], cut.FindAll(".match-list a").Select(a => a.GetAttribute("href")));
        Assert.Equal("Your matches", cut.Find("h2").TextContent);
        Assert.False(Button(cut, "Start a match")!.HasAttribute("disabled"));
    }

    [Fact]
    public void A_member_with_no_matches_is_shown_no_list_only_how_to_start_one()
    {
        SignIn();
        Service.Get(Mine, Array.Empty<MyMatch>());

        var cut = Render<MatchStartView>();

        cut.WaitForAssertion(() => Assert.Contains($"GET {Mine}", Service.Calls));
        Assert.Empty(cut.FindAll("h2"));
        Assert.NotNull(Button(cut, "Start a match"));
        Assert.Contains("Uses the shows you rate highly, follow and watch.", cut.Markup);
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void Starting_a_match_gives_its_link_to_send_and_lists_it_with_the_others()
    {
        SignIn();
        Device.Shares = true;
        Service.Get(Mine, Array.Empty<MyMatch>());
        var cut = Render<MatchStartView>();
        Service.On(HttpMethod.Post, Mine, _ => Service.Json(new MatchStarted(Token, [TheWire, Andor])));
        Service.Get(Mine, new[] { new MyMatch(Token, "open", "inviter", null, null, DateTime.UtcNow.AddSeconds(-5), null) });

        Button(cut, "Start a match")!.Click();

        cut.WaitForAssertion(() => Assert.Equal("https://tv.example/match/abc123", cut.Find("input[aria-label='Your match link']").GetAttribute("value")));
        Assert.Contains("Send this link to one friend.", cut.Markup);
        Assert.Null(Button(cut, "Start a match"));
        Assert.Equal([$"match/{Token}"], cut.FindAll(".match-list a").Select(a => a.GetAttribute("href")));
        Assert.Equal(["The Wire", "Andor"], cut.FindAll(".match-nameable label").Select(Text));

        Button(cut, "Share link")!.Click();

        cut.WaitForAssertion(() => Assert.NotNull(Button(cut, "Copied")));
        Assert.Equal(("Match your TV taste with mine on Couch Club", "https://tv.example/match/abc123"), Assert.Single(Device.Shared));
    }

    [Fact]
    public void Unticking_a_show_of_a_match_just_started_saves_at_once_that_it_isnt_to_be_named()
    {
        SignIn();
        var cut = Render<MatchStartView>();
        Service.On(HttpMethod.Post, Mine, _ => Service.Json(new MatchStarted(Token, [TheWire, Andor])));
        Button(cut, "Start a match")!.Click();
        cut.WaitForElement(".match-nameable");

        cut.FindAll(".match-nameable input")[0].Change(false);
        cut.FindAll(".match-nameable input")[0].Change(true);
        cut.FindAll(".match-nameable input")[1].Change(false);

        cut.WaitForAssertion(() => Assert.Equal([$$"""{"unnamed":["{{TheWire.ShowId}}"]}""", """{"unnamed":[]}""", $$"""{"unnamed":["{{Andor.ShowId}}"]}"""],
            Service.Sent(HttpMethod.Put, $"{Mine}/{Token}/unnamed")));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_match_that_cant_be_started_says_why_and_can_be_tried_again()
    {
        SignIn();
        var cut = Render<MatchStartView>();
        Service.On(HttpMethod.Post, Mine, _ => StandIn("""{"detail":"Rate or follow a few shows first."}""", HttpStatusCode.Conflict));

        Button(cut, "Start a match")!.Click();

        cut.WaitForAssertion(() => Assert.Equal("Rate or follow a few shows first.", cut.Find("[role=alert] span").TextContent));
        Assert.False(Button(cut, "Start a match")!.HasAttribute("disabled"));

        Service.On(HttpMethod.Post, Mine, _ => Service.Json(new MatchStarted(Token, [])));
        Button(cut, "Start a match")!.Click();

        cut.WaitForElement("input[aria-label='Your match link']");
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void Matches_that_cant_be_listed_say_so_and_one_can_still_be_started()
    {
        SignIn();
        Service.Fails(HttpMethod.Get, Mine);

        var cut = Render<MatchStartView>();

        cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll(".match-list"));
        Assert.False(Button(cut, "Start a match")!.HasAttribute("disabled"));
    }

    [Fact]
    public void A_start_the_service_gives_nothing_back_for_says_so()
    {
        // Nothing answers the change: a 204, which the client reads as no match started.
        SignIn();
        var cut = Render<MatchStartView>();

        Button(cut, "Start a match")!.Click();

        cut.WaitForAssertion(() => Assert.Contains($"POST {Mine}", Service.Calls));
        cut.WaitForElement("[role=alert]", TimeSpan.FromSeconds(2));
    }
}
