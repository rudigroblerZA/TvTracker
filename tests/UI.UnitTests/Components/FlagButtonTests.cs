using System.Net;
using AngleSharp.Dom;
using Bunit;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// The flag on someone else's comment or community insight: a reason picked, a note if the reader has one, and
/// what became of it said in the button's place.
/// </summary>
public class FlagButtonTests : PageTests
{
    private static readonly Guid Id = Guid.Parse("5a6b7c8d-0000-0000-0000-000000000001");
    private static readonly string CommentFlag = $"ratings/api/v1/comments/{Id}/flag";
    private static readonly string InsightFlag = $"ratings/api/v1/community-insights/{Id}/flag";
    private static readonly string[] Reasons = ["Spoiler", "Abusive", "Spam", "Off-topic", "Wrong or misleading"];

    private readonly List<FlagResult> flagged = [];

    private IRenderedComponent<FlagButton> Show(string kind = "comment", bool already = false) => Render<FlagButton>(p => p
        .Add(x => x.Kind, kind)
        .Add(x => x.Id, Id)
        .Add(x => x.Flagged, already)
        .Add(x => x.OnFlagged, flagged.Add));

    /// <summary>
    /// The button as opened: the reasons, the note and the two buttons under them.
    /// </summary>
    private IRenderedComponent<FlagButton> Opened(string kind = "comment")
    {
        var cut = Show(kind);
        Button(cut, "Flag").Click();
        return cut;
    }

    /// <summary>
    /// The button that says <paramref name="says"/>. Opened, that is the one that sends the flag for "Flag", as it was
    /// the one that opened the form before.
    /// </summary>
    private static IElement Button(IRenderedComponent<FlagButton> cut, string says) =>
        cut.FindAll("button").Single(b => Text(b) == says);

    private void Answers(bool hidden = false, bool markedSpoiler = false) =>
        Service.On(HttpMethod.Post, CommentFlag, _ => Service.Json(new FlagResult(hidden, markedSpoiler)));

    [Fact]
    public void It_starts_as_a_button_that_asks_nothing_of_the_service()
    {
        var cut = Show();

        Assert.Equal(["Flag"], Texts(cut, "button"));
        Assert.Empty(Service.Calls);
    }

    [Fact]
    public void Something_the_reader_already_flagged_says_so_and_can_not_be_flagged_again()
    {
        var cut = Show(already: true);

        Assert.Equal("Flagged", Text(cut.Find("span")));
        Assert.Empty(cut.FindAll("button"));
    }

    [Fact]
    public void Opened_it_asks_why_and_waits_for_a_reason_before_it_can_be_sent()
    {
        var cut = Opened();

        Assert.Equal(Reasons, Texts(cut, ".chips button"));
        Assert.True(Button(cut, "Flag").HasAttribute("disabled"));

        Button(cut, "Spam").Click();

        Assert.False(Button(cut, "Flag").HasAttribute("disabled"));
    }

    [Fact]
    public void The_reason_picked_is_the_one_marked_as_pressed()
    {
        var cut = Opened();
        Assert.All(cut.FindAll(".chips button"), b => Assert.Equal("false", b.GetAttribute("aria-pressed")));

        Button(cut, "Abusive").Click();

        Assert.Equal(["Abusive"], Texts(cut, ".chips button[aria-pressed=true]"));
        Assert.Equal(4, cut.FindAll(".chips button[aria-pressed=false]").Count);

        // One reason at a time: another takes its place.
        Button(cut, "Spam").Click();

        Assert.Equal(["Spam"], Texts(cut, ".chips button[aria-pressed=true]"));
    }

    [Fact]
    public void A_comment_is_flagged_with_the_reason_and_the_note_without_the_space_around_it()
    {
        Answers();
        var cut = Opened();

        Button(cut, "Spoiler").Click();
        cut.Find("input").Change("  gives away the ending  ");
        Button(cut, "Flag").Click();

        cut.WaitForAssertion(() => Assert.Equal("Flagged · thanks", Text(cut.Find("span"))));
        Assert.Equal(["""{"reason":"spoiler","note":"gives away the ending"}"""], Service.Sent(HttpMethod.Post, CommentFlag));
        Assert.Empty(cut.FindAll("button"));
        Assert.Equal([new FlagResult(false, false)], flagged);
    }

    [Fact]
    public void An_insight_is_flagged_at_its_own_address_and_an_empty_note_is_not_sent_as_one()
    {
        Service.On(HttpMethod.Post, InsightFlag, _ => Service.Json(new FlagResult(Hidden: false, MarkedSpoiler: false)));
        var cut = Opened("insight");

        Button(cut, "Wrong or misleading").Click();
        cut.Find("input").Change("   ");
        Button(cut, "Flag").Click();

        cut.WaitForAssertion(() => Assert.Equal("Flagged · thanks", Text(cut.Find("span"))));
        Assert.Equal(["""{"reason":"wrong","note":null}"""], Service.Sent(HttpMethod.Post, InsightFlag));
        Assert.Empty(Service.Sent(HttpMethod.Post, CommentFlag));
    }

    [Fact]
    public void Each_reason_is_sent_under_the_name_the_service_knows_it_by()
    {
        Answers();

        foreach (var reason in Reasons)
        {
            var cut = Opened();
            Button(cut, reason).Click();
            Button(cut, "Flag").Click();
            cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("button")));
        }

        Assert.Equal(["spoiler", "abuse", "spam", "off-topic", "wrong"], Service.Sent(HttpMethod.Post, CommentFlag).Select(s => s.Split('"')[3]));
    }

    [Fact]
    public void A_flag_that_hides_it_says_it_is_hidden_until_a_moderator_looks()
    {
        Answers(hidden: true);
        var cut = Opened();

        Button(cut, "Abusive").Click();
        Button(cut, "Flag").Click();

        cut.WaitForAssertion(() => Assert.Equal("Flagged · hidden until a moderator looks", Text(cut.Find("span"))));
        Assert.Equal([new FlagResult(true, false)], flagged);
    }

    [Fact]
    public void A_flag_that_makes_it_a_spoiler_says_it_is_now_marked_as_one()
    {
        Answers(markedSpoiler: true);
        var cut = Opened();

        Button(cut, "Spoiler").Click();
        Button(cut, "Flag").Click();

        cut.WaitForAssertion(() => Assert.Equal("Flagged · now marked as a spoiler", Text(cut.Find("span"))));
    }

    [Fact]
    public void Something_deleted_before_the_flag_arrived_is_said_to_be_gone_and_nobody_is_told_it_was_flagged()
    {
        Service.Fails(HttpMethod.Post, CommentFlag, HttpStatusCode.NotFound);
        var cut = Opened();

        Button(cut, "Spam").Click();
        Button(cut, "Flag").Click();

        cut.WaitForAssertion(() => Assert.Equal("It's gone already", Text(cut.Find("span"))));
        Assert.Empty(flagged);
    }

    [Fact]
    public void A_flag_the_service_fails_says_so_under_the_form_and_can_be_sent_again()
    {
        Service.Fails(HttpMethod.Post, CommentFlag);
        var cut = Opened();
        Button(cut, "Spam").Click();
        cut.Find("input").Change("the same link five times");

        Button(cut, "Flag").Click();

        cut.WaitForAssertion(() => Assert.Equal("Something went wrong on our side. Please try again.", Text(cut.Find(".danger"))));
        // The form is as it was left: the reason, the note, and a button that can be pressed.
        Assert.Equal(["Spam"], Texts(cut, ".chips button.active"));
        Assert.Equal("the same link five times", cut.Find("input").GetAttribute("value"));
        Assert.False(Button(cut, "Flag").HasAttribute("disabled"));
        Assert.Empty(flagged);

        Answers();
        Button(cut, "Flag").Click();

        cut.WaitForAssertion(() => Assert.Equal("Flagged · thanks", Text(cut.Find("span"))));
        Assert.Equal(2, Service.Sent(HttpMethod.Post, CommentFlag).Count);
    }

    [Fact]
    public void Without_a_connection_it_says_so()
    {
        var cut = Opened();
        Button(cut, "Spam").Click();
        Service.Unreachable = true;

        Button(cut, "Flag").Click();

        cut.WaitForAssertion(() => Assert.Equal("Can't connect right now. Check your connection, or try again in a moment.", Text(cut.Find(".danger"))));
    }

    [Fact]
    public void A_session_that_has_ended_says_to_sign_in_again()
    {
        Service.Fails(HttpMethod.Post, CommentFlag, HttpStatusCode.Unauthorized);
        var cut = Opened();
        Button(cut, "Spam").Click();

        Button(cut, "Flag").Click();

        cut.WaitForAssertion(() => Assert.Equal("Your session has ended. Please sign in again.", Text(cut.Find(".danger"))));
    }

    [Fact]
    public void Cancel_closes_the_form_without_flagging()
    {
        var cut = Opened();
        Button(cut, "Spam").Click();

        Button(cut, "Cancel").Click();

        Assert.Equal(["Flag"], Texts(cut, "button"));
        Assert.Empty(Service.Calls);
    }

    [Fact]
    public void A_failure_is_not_still_said_when_the_form_is_closed_and_opened_again()
    {
        Service.Fails(HttpMethod.Post, CommentFlag);
        var cut = Opened();
        Button(cut, "Spam").Click();
        Button(cut, "Flag").Click();
        cut.WaitForElement(".danger");

        Button(cut, "Cancel").Click();
        Button(cut, "Flag").Click();

        Assert.Empty(cut.FindAll(".danger"));
    }
}
