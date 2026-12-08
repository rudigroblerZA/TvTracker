using System.Net;
using System.Text.Json;
using Bunit;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// Viewers' tips about a show or an episode: the list with spoilers covered, a member's own tips with what others
/// made of them, marking one helpful, flagging, deleting, and sharing a new one.
/// </summary>
public class CommunityInsightsSectionTests : PageTests
{
    private static readonly Guid Show = Guid.NewGuid(), Episode = Guid.NewGuid(), TipId = Guid.NewGuid();

    private static readonly string Path = $"ratings/api/v1/shows/{Show}/community-insights";

    private static readonly string TipPath = $"ratings/api/v1/community-insights/{TipId}";

    private static CommunityInsight Tip(string text = "It gets good at episode 3.", bool spoiler = false, int helpful = 0, bool voted = false, bool mine = false,
        string? hidden = null, Guid? id = null) =>
        new(id ?? TipId, Show, null, "Bea", text, spoiler, helpful, voted, mine, false, hidden, DateTime.UtcNow.AddDays(-2).AddHours(-1));

    private static CommunityInsights Tips(params CommunityInsight[] tips) => new(tips.Length, tips);

    private IRenderedComponent<CommunityInsightsSection> Open(Guid? episode = null)
    {
        var cut = Render<CommunityInsightsSection>(p => p.Add(s => s.ShowId, Show).Add(s => s.EpisodeId, episode));
        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));
        return cut;
    }

    private IRenderedComponent<CommunityInsightsSection> Writing()
    {
        var cut = Open();
        cut.WaitForElement(".insight-list, p.muted:not(.small)");
        cut.Find("button.btn-quiet").Click();
        return cut;
    }

    [Fact]
    public void A_show_with_no_tips_yet_says_so_and_asks_for_one()
    {
        Service.Get(Path, Tips());

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains("Nothing yet. Know something others should?", cut.Markup));
        Assert.Equal("From viewers", Text(cut.Find("h2")));
        Assert.Equal("Tips about this show from people who watched it · the most helpful first.", Text(cut.Find("h2 + p")));
        Assert.Equal("Share a tip", cut.Find("button.btn-quiet").TextContent);
        Assert.Equal([""], Service.Queries(Path));
    }

    [Fact]
    public void On_an_episode_the_tips_asked_for_and_talked_about_are_that_episodes()
    {
        Service.Get(Path, Tips());

        var cut = Open(Episode);

        cut.WaitForAssertion(() => Assert.Equal("Tips about this episode · the most helpful first.", Text(cut.Find("h2 + p"))));
        Assert.Equal([$"episodeId={Episode}"], Service.Queries(Path));
    }

    [Fact]
    public void Tips_are_listed_with_who_wrote_them_when_and_how_many_found_them_helpful()
    {
        Service.Get(Path, new CommunityInsights(14, [Tip(helpful: 3, voted: true), Tip("Don't skip the pilot, it matters.", id: Guid.NewGuid())]));

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal(["It gets good at episode 3.", "Don't skip the pilot, it matters."], Texts(cut, ".insight-text")));
        Assert.Equal("From viewers 14", Text(cut.Find("h2")));
        Assert.Equal(["Bea · 2 days ago", "Bea · 2 days ago"], Texts(cut, ".insight-meta > span.muted"));
        Assert.Equal(["Helpful · 3", "Helpful"], Texts(cut, ".insight-meta .chip"));
        Assert.Equal(["true", "false"], cut.FindAll(".insight-meta .chip").Select(c => c.GetAttribute("aria-pressed")));
        Assert.DoesNotContain("Nothing yet", cut.Markup);
    }

    [Fact]
    public void A_spoiler_stays_covered_until_the_reader_asks_for_it()
    {
        Service.Get(Path, Tips(Tip("The butler did it, watch for him.", spoiler: true)));
        var cut = Open();
        cut.WaitForAssertion(() => Assert.Equal("Spoiler · show it", cut.Find("li button.link").TextContent));
        Assert.DoesNotContain("The butler did it", cut.Markup);

        cut.Find("li button.link").Click();

        Assert.Equal("Spoiler The butler did it, watch for him.", Text(cut.Find(".insight-text")));
    }

    [Theory]
    [InlineData(0, "0 found this helpful")]
    [InlineData(1, "1 person found this helpful")]
    [InlineData(5, "5 found this helpful")]
    public void A_members_own_tip_isnt_covered_says_what_others_made_of_it_and_can_only_be_deleted(int helpful, string found)
    {
        Service.Get(Path, Tips(Tip("The butler did it, watch for him.", spoiler: true, helpful: helpful, mine: true)));

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal("Spoiler The butler did it, watch for him.", Text(cut.Find(".insight-text"))));
        Assert.Equal(["Bea · 2 days ago", found], Texts(cut, ".insight-meta > span.muted"));
        Assert.Equal(["Delete"], Texts(cut, ".insight-meta button"));
    }

    [Theory]
    [InlineData("held", "Only you see this until a moderator checks it")]
    [InlineData("flags", "Hidden after flags · waiting for a moderator")]
    [InlineData("removed", "Removed by a moderator")]
    public void A_tip_others_cant_see_says_why(string reason, string label)
    {
        Service.Get(Path, Tips(Tip(mine: true, hidden: reason)));

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal(label, Text(cut.Find(".insight-meta .tag"))));
    }

    [Fact]
    public void Marking_a_tip_helpful_sends_it_and_shows_what_the_service_then_says()
    {
        Service.Get(Path, Tips(Tip(helpful: 3)));
        var cut = Open();
        cut.WaitForElement(".insight-meta .chip");
        Service.Get(Path, Tips(Tip(helpful: 4, voted: true)));

        cut.Find(".insight-meta .chip").Click();

        cut.WaitForAssertion(() => Assert.Equal("Helpful · 4", Text(cut.Find(".insight-meta .chip"))));
        Assert.Equal("true", cut.Find(".insight-meta .chip").GetAttribute("aria-pressed"));
        Assert.Contains($"PUT {TipPath}/helpful", Service.Calls);
    }

    [Fact]
    public void Taking_helpful_back_sends_that()
    {
        Service.Get(Path, Tips(Tip(helpful: 4, voted: true)));
        var cut = Open();
        cut.WaitForElement(".insight-meta .chip");
        Service.Get(Path, Tips(Tip(helpful: 3)));

        cut.Find(".insight-meta .chip").Click();

        cut.WaitForAssertion(() => Assert.Equal("Helpful · 3", Text(cut.Find(".insight-meta .chip"))));
        Assert.Contains($"DELETE {TipPath}/helpful", Service.Calls);
        Assert.DoesNotContain($"PUT {TipPath}/helpful", Service.Calls);
    }

    [Fact]
    public void A_helpful_mark_the_service_refuses_is_said_and_the_tip_stays_as_it_was()
    {
        Service.Get(Path, Tips(Tip(helpful: 3)));
        Service.Fails(HttpMethod.Put, $"{TipPath}/helpful");
        var cut = Open();
        cut.WaitForElement(".insight-meta .chip");

        cut.Find(".insight-meta .chip").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Something went wrong on our side. Please try again."], Alerts(cut)));
        Assert.Equal("Helpful · 3", Text(cut.Find(".insight-meta .chip")));
    }

    [Fact]
    public void Deleting_ones_own_tip_sends_it_and_the_tip_is_gone()
    {
        Service.Get(Path, Tips(Tip(mine: true)));
        var cut = Open();
        cut.WaitForElement(".insight-meta button.link");
        Service.Get(Path, Tips());

        cut.Find(".insight-meta button.link").Click();

        cut.WaitForAssertion(() => Assert.Contains("Nothing yet.", cut.Markup));
        Assert.Contains($"DELETE {TipPath}", Service.Calls);
        Assert.Empty(cut.FindAll(".insight-list"));
    }

    [Fact]
    public void A_tip_is_shared_once_it_is_ten_characters_long_and_then_shows_in_the_list()
    {
        Service.Get(Path, Tips());
        var cut = Writing();
        Assert.True(cut.Find("button[type=submit]").HasAttribute("disabled"));
        cut.Find("textarea").Input("Too short");
        Assert.True(cut.Find("button[type=submit]").HasAttribute("disabled"));
        Service.Get(Path, Tips(Tip("Skip the clip show in season 2.", spoiler: true, mine: true)));

        cut.Find("textarea").Input("  Skip the clip show in season 2.  ");
        Assert.False(cut.Find("button[type=submit]").HasAttribute("disabled"));
        cut.Find("input[type=checkbox]").Change(true);
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal(["Spoiler Skip the clip show in season 2."], Texts(cut, ".insight-text")));
        using var sent = JsonDocument.Parse(Assert.Single(Service.Sent(HttpMethod.Post, Path)));
        Assert.Equal(JsonValueKind.Null, sent.RootElement.GetProperty("episodeId").ValueKind);
        Assert.Equal("Skip the clip show in season 2.", sent.RootElement.GetProperty("text").GetString());
        Assert.True(sent.RootElement.GetProperty("isSpoiler").GetBoolean());
        // The form is put away, empty for the next tip.
        Assert.Empty(cut.FindAll("form"));
        cut.Find("button.btn-quiet").Click();
        Assert.Equal("", cut.Find("textarea").GetAttribute("value") ?? "");
        Assert.False(cut.Find("input[type=checkbox]").HasAttribute("checked"));
    }

    [Fact]
    public void A_tip_about_an_episode_is_sent_with_the_episode()
    {
        Service.Get(Path, Tips());
        var cut = Open(Episode);
        cut.WaitForAssertion(() => Assert.Contains("Nothing yet.", cut.Markup));
        cut.Find("button.btn-quiet").Click();

        cut.Find("textarea").Input("Rewatch the cold open first.");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Single(Service.Sent(HttpMethod.Post, Path)));
        using var sent = JsonDocument.Parse(Service.Sent(HttpMethod.Post, Path)[0]);
        Assert.Equal(Episode, sent.RootElement.GetProperty("episodeId").GetGuid());
        Assert.False(sent.RootElement.GetProperty("isSpoiler").GetBoolean());
    }

    [Fact]
    public void Cancel_puts_the_form_away_without_sending_anything()
    {
        Service.Get(Path, Tips());
        var cut = Writing();
        cut.Find("textarea").Input("Skip the clip show in season 2.");

        cut.Find("form button[type=button]").Click();

        Assert.Empty(cut.FindAll("form"));
        Assert.Empty(Service.Sent(HttpMethod.Post, Path));
    }

    [Fact]
    public void A_tip_the_service_refuses_is_said_and_stays_in_the_form_to_send_again()
    {
        Service.Get(Path, Tips());
        Service.On(HttpMethod.Post, Path, _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"detail":"You've shared a lot of tips today. Try again tomorrow."}""", System.Text.Encoding.UTF8, "application/problem+json")
        });
        var cut = Writing();
        cut.Find("textarea").Input("Skip the clip show in season 2.");

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal(["You've shared a lot of tips today. Try again tomorrow."], Alerts(cut)));
        Assert.Equal("Skip the clip show in season 2.", cut.Find("textarea").GetAttribute("value"));
        Assert.False(cut.Find("button[type=submit]").HasAttribute("disabled"));

        // The service takes it after all.
        Service.On(HttpMethod.Post, Path, _ => new HttpResponseMessage(HttpStatusCode.NoContent));
        Service.Get(Path, Tips(Tip("Skip the clip show in season 2.", mine: true)));
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal(["Skip the clip show in season 2."], Texts(cut, ".insight-text")));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void Tips_that_cant_be_read_say_so_and_reading_them_again_takes_the_notice_down()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        cut.WaitForAssertion(() => Assert.Equal(["Something went wrong on our side. Please try again."], Alerts(cut)));
        Assert.DoesNotContain("Nothing yet.", cut.Markup);
        Service.Get(Path, Tips(Tip()));

        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Equal(["It gets good at episode 3."], Texts(cut, ".insight-text")));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void Flagging_a_tip_sends_the_reason_and_reads_the_list_again()
    {
        Service.Get(Path, Tips(Tip()));
        Service.On(HttpMethod.Post, $"{TipPath}/flag", _ => Service.Json(new FlagResult(true, false)));
        var cut = Open();
        cut.WaitForElement(".insight-meta .chip");
        Service.Get(Path, Tips());

        cut.FindAll(".insight-meta button").Single(b => b.TextContent == "Flag").Click();
        cut.FindAll(".flag-form .chip").Single(b => b.TextContent == "Spam").Click();
        cut.Find(".flag-form .actions button.btn").Click();

        cut.WaitForAssertion(() => Assert.Contains("Nothing yet.", cut.Markup));
        Assert.Contains("\"reason\":\"spam\"", Assert.Single(Service.Sent(HttpMethod.Post, $"{TipPath}/flag")));
    }
}
