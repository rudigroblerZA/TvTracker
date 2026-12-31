using System.Net;
using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Moderation: the comments and tips that were flagged or held, the corrections members suggested, the ones lately
/// accepted and the log of what moderators did, with a button for each thing a moderator can do about them.
/// </summary>
public class ModerationPageTests : PageTests
{
    private const string Path = "ratings/api/v1/moderation";

    private static readonly Guid Show = Guid.NewGuid(), Episode = Guid.NewGuid();

    private static readonly ModerationQueue Nothing = new([], [], [], []);

    // A little past the hour, so "2 h ago" doesn't turn on the minute the test runs in.
    private static DateTime HoursAgo(int hours) => DateTime.UtcNow.AddHours(-hours).AddMinutes(-5);

    private static ModeratedPost Post(string kind = "comment", string text = "First!", Guid? episode = null, string? hidden = null, bool spoiler = false, params PostFlag[] flags) =>
        new(kind, Guid.NewGuid(), Show, episode, "Ann", text, spoiler, hidden, HoursAgo(2), flags);

    private static Correction Suggested(string field = "episode-title", string suggested = "Pilot", string? current = null, string? note = null,
        string? context = "Severance", Guid? episode = null) =>
        new(Guid.NewGuid(), Show, episode, field, current, suggested, note, context, "Bo", "pending", null, null, HoursAgo(3));

    private IRenderedComponent<ModerationPage> Open(ModerationQueue? queue = null)
    {
        SignIn();
        if (queue is not null)
        {
            Service.Get(Path, queue);
        }
        var cut = Render<ModerationPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<ModerationPage> cut, string text) => cut.FindAll("button").First(b => b.TextContent.Trim() == text);

    private static List<string> Headings(IRenderedComponent<ModerationPage> cut) => [.. cut.FindAll("h2").Select(Text)];

    // The calls to the moderation service, the profile and the rest of what a signed-in page asks left out.
    private List<string> Asked => [.. Service.Calls.Where(c => c.Contains(Path, StringComparison.Ordinal))];

    [Fact]
    public void Signed_out_it_asks_to_sign_in_as_a_moderator()
    {
        Service.Get(Path, Nothing);

        var cut = Render<ModerationPage>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in as a moderator to see this page.", cut.Markup));
        Assert.Empty(cut.FindAll("h2"));
        Assert.Equal("settings", cut.Find("a").GetAttribute("href"));
    }

    [Fact]
    public void A_member_who_isnt_a_moderator_is_told_the_page_is_for_moderators()
    {
        // The service answers a member without the role as though there were no such page.
        var cut = Open();

        Assert.Contains("Only moderators can see this page.", cut.Markup);
        Assert.Empty(cut.FindAll("h2"));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void An_empty_queue_says_nothing_is_waiting_and_leaves_out_the_accepted_and_the_log()
    {
        var cut = Open(Nothing);

        Assert.Equal(["Flagged and held 0", "Suggested corrections 0"], Headings(cut));
        Assert.Equal(2, cut.FindAll("p").Count(p => p.TextContent == "Nothing waiting."));
        Assert.Empty(cut.FindAll("button"));
    }

    [Fact]
    public void A_post_says_what_it_is_whose_how_old_and_where_it_was_posted()
    {
        var comment = Post("comment", "Loved it", episode: Episode);
        var tip = Post("insight", "Skip the recap");

        var cut = Open(Nothing with { Posts = [comment, tip] });

        Assert.Contains("Flagged and held 2", Headings(cut));
        var posts = cut.FindAll("li.panel");
        Assert.StartsWith("Comment by Ann · 2 h ago · where", Text(posts[0]));
        Assert.Contains("Loved it", posts[0].TextContent);
        Assert.Equal($"episodes/{Episode}", posts[0].QuerySelector("a")!.GetAttribute("href"));
        Assert.StartsWith("Tip by Ann · 2 h ago · where", Text(posts[1]));
        Assert.Equal($"shows/{Show}", posts[1].QuerySelector("a")!.GetAttribute("href"));
        Assert.Single(cut.FindAll("p"), p => p.TextContent == "Nothing waiting.");
    }

    [Fact]
    public void A_post_is_marked_as_held_as_hidden_by_flags_and_as_a_spoiler()
    {
        var cut = Open(Nothing with { Posts = [Post(text: "a link", hidden: "held"), Post(text: "rude", hidden: "flags", spoiler: true), Post(text: "fine")] });

        var tags = cut.FindAll("li.panel").Select(p => p.QuerySelectorAll(".tag").Select(t => t.TextContent).ToList()).ToList();
        Assert.Equal(["Held"], tags[0]);
        Assert.Equal(["Hidden by flags", "Spoiler"], tags[1]);
        Assert.Empty(tags[2]);
    }

    [Fact]
    public void A_posts_flags_give_each_reason_its_note_and_its_age()
    {
        var cut = Open(Nothing with { Posts = [Post(flags: [new PostFlag("spoiler", "gives away the ending", HoursAgo(1)), new PostFlag("spam", null, HoursAgo(5))]), Post()] });

        var posts = cut.FindAll("li.panel");
        Assert.Equal(["spoiler: gives away the ending · 1 h ago", "spam · 5 h ago"], posts[0].QuerySelectorAll("ul li").Select(Text));
        Assert.Empty(posts[1].QuerySelectorAll("ul"));
    }

    [Fact]
    public void Restore_asks_for_the_post_to_be_shown_again_and_reads_the_queue_anew()
    {
        var post = Post("comment");
        var cut = Open(Nothing with { Posts = [post] });
        Service.Get(Path, Nothing with { Log = [new ModerationLogItem("Ann", "restore", "comment", post.Id, "First!", DateTime.UtcNow)] });

        Button(cut, "Restore").Click();

        cut.WaitForAssertion(() => Assert.Contains("Flagged and held 0", Headings(cut)));
        Assert.Equal([$"GET {Path}", $"POST {Path}/posts/comment/{post.Id}/restore", $"GET {Path}"], Asked);
        Assert.Contains("Ann restored a comment", Text(cut.Find(".moderation-log")));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void Remove_asks_for_the_post_to_be_taken_down()
    {
        var tip = Post("insight");
        var cut = Open(Nothing with { Posts = [tip] });
        Service.Get(Path, Nothing);

        Button(cut, "Remove").Click();

        cut.WaitForAssertion(() => Assert.Contains("Flagged and held 0", Headings(cut)));
        Assert.Equal([$"GET {Path}", $"POST {Path}/posts/insight/{tip.Id}/remove", $"GET {Path}"], Asked);
    }

    [Fact]
    public void A_correction_says_what_it_is_about_whose_it_is_and_what_is_there_now()
    {
        var title = Suggested("episode-title", "Good News About Hell", current: "Good News", note: "As on screen", context: "Severance S01E01", episode: Episode);
        var other = Suggested("other", "The poster is wrong", context: null);

        var cut = Open(Nothing with { Corrections = [title, other] });

        Assert.Contains("Suggested corrections 2", Headings(cut));
        var rows = cut.FindAll("li.panel");
        Assert.Equal("Severance S01E01", rows[0].QuerySelector("a")!.TextContent);
        Assert.Equal($"episodes/{Episode}", rows[0].QuerySelector("a")!.GetAttribute("href"));
        Assert.Contains("Title · from Bo · 3 h ago", Text(rows[0]));
        Assert.Contains("Now: Good News", Text(rows[0]));
        Assert.Contains("Note: As on screen", Text(rows[0]));
        Assert.Equal("Good News About Hell", rows[0].QuerySelector("label input")!.GetAttribute("value"));

        // No episode, no name for the show, nothing there now and no note.
        Assert.Equal("A show", rows[1].QuerySelector("a")!.TextContent);
        Assert.Equal($"shows/{Show}", rows[1].QuerySelector("a")!.GetAttribute("href"));
        Assert.Contains("Other · from Bo", Text(rows[1]));
        Assert.DoesNotContain("Now:", rows[1].TextContent);
        Assert.DoesNotContain("Note:", rows[1].TextContent);
    }

    [Theory]
    [InlineData("show-summary", "Summary", true)]
    [InlineData("episode-summary", "Summary", true)]
    [InlineData("other", "Other", true)]
    [InlineData("episode-title", "Title", false)]
    [InlineData("episode-airdate", "Air date", false)]
    [InlineData("episode-runtime", "Runtime (minutes)", false)]
    public void A_long_kind_of_value_is_edited_in_a_box_of_several_lines_and_a_short_one_in_a_line(string field, string label, bool lines)
    {
        var cut = Open(Nothing with { Corrections = [Suggested(field, "the value")] });

        var row = cut.Find("li.panel");
        Assert.Contains($"{label} · from Bo", Text(row));
        Assert.Equal("the value", row.QuerySelector(lines ? "label textarea" : "label input[type=text]")!.GetAttribute("value"));
        Assert.Null(row.QuerySelector(lines ? "label input" : "label textarea"));
    }

    [Fact]
    public void Accept_as_suggested_sends_no_value_of_its_own_and_reads_the_queue_anew()
    {
        var correction = Suggested("episode-runtime", "45");
        var cut = Open(Nothing with { Corrections = [correction] });
        Service.Get(Path, Nothing with { Accepted = [correction with { Status = "accepted", ReviewedBy = "Ann", ReviewedAtUtc = HoursAgo(1) }] });

        Button(cut, "Accept").Click();

        cut.WaitForAssertion(() => Assert.Contains("Recently accepted", Headings(cut)));
        Assert.Equal(["""{"value":null}"""], Service.Sent(HttpMethod.Post, $"{Path}/corrections/{correction.Id}/accept"));
        Assert.Contains("Suggested corrections 0", Headings(cut));
        Assert.Contains("Runtime (minutes): 45 Accepted by Ann · 1 h ago", Text(cut.Find("li.panel")));
    }

    [Fact]
    public void Accept_sends_the_value_as_the_moderator_edited_it()
    {
        var correction = Suggested("show-summary", "A office drama.");
        var cut = Open(Nothing with { Corrections = [correction] });

        cut.Find("label textarea").Input("An office drama.");
        Assert.Equal("An office drama.", cut.Find("label textarea").GetAttribute("value"));
        Button(cut, "Accept").Click();

        cut.WaitForAssertion(() => Assert.Equal(["""{"value":"An office drama."}"""], Service.Sent(HttpMethod.Post, $"{Path}/corrections/{correction.Id}/accept")));
    }

    [Fact]
    public void An_edit_goes_with_its_own_correction_only_and_outlives_a_change_to_another()
    {
        var first = Suggested("episode-title", "Pilot");
        var second = Suggested("episode-title", "Finale");
        var cut = Open(Nothing with { Corrections = [first, second] });
        cut.FindAll("label input")[0].Input("The Pilot");
        Assert.Equal(["The Pilot", "Finale"], cut.FindAll("label input").Select(i => i.GetAttribute("value")));
        Service.Get(Path, Nothing with { Corrections = [first] });

        cut.FindAll("button").Where(b => b.TextContent == "Accept").ElementAt(1).Click();

        cut.WaitForAssertion(() => Assert.Contains("Suggested corrections 1", Headings(cut)));
        Assert.Equal("The Pilot", cut.Find("label input").GetAttribute("value"));
        Assert.Equal(["""{"value":null}"""], Service.Sent(HttpMethod.Post, $"{Path}/corrections/{second.Id}/accept"));
    }

    [Fact]
    public void Reject_says_so_without_a_value_edited_or_not()
    {
        var correction = Suggested();
        var cut = Open(Nothing with { Corrections = [correction] });
        cut.Find("label input").Input("Something else");
        Service.Get(Path, Nothing);

        Button(cut, "Reject").Click();

        cut.WaitForAssertion(() => Assert.Contains("Suggested corrections 0", Headings(cut)));
        Assert.Equal([""], Service.Sent(HttpMethod.Post, $"{Path}/corrections/{correction.Id}/reject"));
        Assert.Equal([$"GET {Path}", $"POST {Path}/corrections/{correction.Id}/reject", $"GET {Path}"], Asked);
    }

    [Fact]
    public void An_accepted_correction_says_what_was_set_by_whom_and_can_be_reverted()
    {
        var onShow = Suggested("show-summary", "Short.", context: null) with { Status = "accepted", ReviewedBy = "Mo" };
        var onEpisode = Suggested("episode-airdate", "2022-02-18", context: "Severance S01E01", episode: Episode) with { Status = "accepted", ReviewedBy = "Mo", ReviewedAtUtc = HoursAgo(4) };
        var cut = Open(Nothing with { Accepted = [onShow, onEpisode] });

        var rows = cut.FindAll("li.panel");
        // Accepted before the time was kept: by whom, and no more.
        Assert.Equal("A show Summary: Short. Accepted by Mo", Text(rows[0].QuerySelector(".flag-body")!));
        Assert.Equal($"shows/{Show}", rows[0].QuerySelector("a")!.GetAttribute("href"));
        Assert.Equal("Severance S01E01 Air date: 2022-02-18 Accepted by Mo · 4 h ago", Text(rows[1].QuerySelector(".flag-body")!));
        Assert.Equal($"episodes/{Episode}", rows[1].QuerySelector("a")!.GetAttribute("href"));

        Service.Get(Path, Nothing);
        Button(cut, "Revert").Click();

        cut.WaitForAssertion(() => Assert.DoesNotContain("Recently accepted", Headings(cut)));
        Assert.Equal([""], Service.Sent(HttpMethod.Post, $"{Path}/corrections/{onShow.Id}/revert"));
    }

    [Fact]
    public void The_log_says_who_did_what_to_what_and_when()
    {
        var cut = Open(Nothing with
        {
            Log =
            [
                new ModerationLogItem("Mo", "restore", "comment", Guid.NewGuid(), "First!", HoursAgo(1)),
                new ModerationLogItem("Mo", "remove", "comment", Guid.NewGuid(), null, HoursAgo(2)),
                new ModerationLogItem("Ann", "accept", "correction", Guid.NewGuid(), "Title: Pilot", HoursAgo(3)),
                new ModerationLogItem("Ann", "reject", "correction", Guid.NewGuid(), null, HoursAgo(4)),
                new ModerationLogItem("Ann", "revert", "correction", Guid.NewGuid(), null, HoursAgo(5)),
                // An action newer than the page knows is given as the service names it.
                new ModerationLogItem("Ann", "pin", "comment", Guid.NewGuid(), null, HoursAgo(6))
            ]
        });

        Assert.Contains("Log", Headings(cut));
        Assert.Equal(["Mo restored a comment · First! · 1 h ago", "Mo removed a comment · 2 h ago", "Ann accepted a correction · Title: Pilot · 3 h ago",
            "Ann rejected a correction · 4 h ago", "Ann reverted a correction · 5 h ago", "Ann pin a comment · 6 h ago"], cut.FindAll(".moderation-log li").Select(Text));
    }

    [Fact]
    public void The_log_calls_a_tip_a_tip_as_the_queue_does()
    {
        var cut = Open(Nothing with { Log = [new ModerationLogItem("Mo", "remove", "insight", Guid.NewGuid(), null, HoursAgo(2))] });

        Assert.Equal(["Mo removed a tip · 2 h ago"], cut.FindAll(".moderation-log li").Select(Text));
    }

    [Fact]
    public void A_queue_that_cant_be_read_says_so_and_can_be_asked_for_again()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        Assert.Contains("Something went wrong on our side", cut.WaitForElement("[role=alert]").TextContent);
        Assert.Empty(cut.FindAll("h2"));
        Assert.DoesNotContain("Only moderators", cut.Markup);

        Service.Get(Path, Nothing with { Posts = [Post()] });
        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Contains("Flagged and held 1", Headings(cut)));
    }

    [Fact]
    public void Once_the_queue_is_read_again_the_notice_that_it_couldnt_be_goes()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        cut.WaitForElement("[role=alert]");

        Service.Get(Path, Nothing);
        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Contains("Flagged and held 0", Headings(cut)));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void Without_a_connection_it_says_so()
    {
        Service.Unreachable = true;

        var cut = Open();

        Assert.Contains("Can't connect right now", cut.WaitForElement("[role=alert]").TextContent);
        Assert.DoesNotContain("Loading…", cut.Markup);
    }

    [Fact]
    public void A_post_that_cant_be_settled_stays_in_the_queue_with_the_reason_and_can_be_tried_again()
    {
        var post = Post();
        var cut = Open(Nothing with { Posts = [post] });
        Service.Fails(HttpMethod.Post, $"{Path}/posts/comment/{post.Id}/remove");

        Button(cut, "Remove").Click();

        Assert.Contains("Something went wrong on our side", cut.WaitForElement("[role=alert]").TextContent);
        Assert.Contains("Flagged and held 1", Headings(cut));
        Assert.All(cut.FindAll("li.panel button"), b => Assert.False(b.HasAttribute("disabled")));

        // The next try goes through and the notice goes with it.
        Service.On(HttpMethod.Post, $"{Path}/posts/comment/{post.Id}/remove", _ => new HttpResponseMessage(HttpStatusCode.NoContent));
        Service.Get(Path, Nothing);
        Button(cut, "Remove").Click();

        cut.WaitForAssertion(() => Assert.Contains("Flagged and held 0", Headings(cut)));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_correction_the_service_refuses_says_why_in_the_services_words()
    {
        var correction = Suggested("episode-airdate", "next week");
        var cut = Open(Nothing with { Corrections = [correction] });
        Service.On(HttpMethod.Post, $"{Path}/corrections/{correction.Id}/accept", _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"errors":{"value":["An air date is a day, like 2024-05-17."]}}""")
        });

        Button(cut, "Accept").Click();

        Assert.Contains("An air date is a day, like 2024-05-17.", cut.WaitForElement("[role=alert]").TextContent);
        Assert.Contains("Suggested corrections 1", Headings(cut));
        Assert.Equal("next week", cut.Find("label input").GetAttribute("value"));
        // Nothing changed, so there was nothing to read again.
        Assert.Single(Asked, c => c == $"GET {Path}");
    }

    [Fact]
    public void A_queue_that_cant_be_read_after_a_change_says_so_and_keeps_what_was_there()
    {
        var post = Post();
        var cut = Open(Nothing with { Posts = [post] });
        Service.Fails(HttpMethod.Get, Path);

        Button(cut, "Restore").Click();

        Assert.Contains("Something went wrong on our side", cut.WaitForElement("[role=alert]").TextContent);
        Assert.Contains($"POST {Path}/posts/comment/{post.Id}/restore", Service.Calls);
        Assert.All(cut.FindAll("li.panel button"), b => Assert.False(b.HasAttribute("disabled")));
    }

    [Fact]
    public void An_edit_unfinished_when_the_session_ends_is_kept_and_comes_back()
    {
        var first = Suggested("episode-title", "Pilot");
        var second = Suggested("episode-title", "Finale");
        var cut = Open(Nothing with { Corrections = [first, second] });
        cut.FindAll("label input")[1].Input("The Fin");

        Connection.ReportSessionEnded();
        cut.Dispose();

        var kept = Device.Drafts["moderation"];
        Assert.Contains("The Fin", kept);
        Assert.DoesNotContain(first.Id.ToString(), kept);
        var again = Render<ModerationPage>();
        again.WaitForAssertion(() => Assert.Equal(["Pilot", "The Fin"], again.FindAll("label input").Select(i => i.GetAttribute("value"))));
    }

    [Fact]
    public void Edits_that_were_settled_or_put_back_arent_kept()
    {
        var first = Suggested("episode-title", "Pilot");
        var second = Suggested("episode-title", "Finale");
        var cut = Open(Nothing with { Corrections = [first, second] });
        cut.FindAll("label input")[0].Input("The Pilot");
        cut.FindAll("label input")[1].Input("The Finale");
        cut.FindAll("label input")[1].Input("Finale");
        Service.Get(Path, Nothing with { Corrections = [second] });
        Button(cut, "Accept").Click();
        cut.WaitForAssertion(() => Assert.Contains("Suggested corrections 1", Headings(cut)));

        Connection.ReportSessionEnded();

        Assert.Empty(Device.Drafts);
    }
}
