using System.Net;
using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// The family page: who shares a Family plan, the owner's invite link, and leaving or removing someone.
/// </summary>
public class FamilyPageTests : PageTests
{
    private const string Family = "identity/api/v1/me/family";

    private static readonly DateTime Joined = new(2026, 3, 9, 0, 0, 0, DateTimeKind.Utc);

    private static FamilyInfo Owned(string? invite = null, bool active = true, params string[] members) =>
        new("owner", active, null, [.. members.Select(m => new FamilyMemberInfo(m.ToLowerInvariant(), m, Joined))], 5, invite);

    private IRenderedComponent<FamilyPage> Open()
    {
        SignIn();
        var cut = Render<FamilyPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    [Fact]
    public void Someone_in_no_family_is_told_how_to_join_one()
    {
        Service.Get(Family, new FamilyInfo("none", false, null, [], 0, null));

        var cut = Open();

        Assert.Contains("open the invite link its owner sends you", cut.Markup);
        Assert.Empty(cut.FindAll(".plan-users, .list-link"));
    }

    [Fact]
    public void A_member_sees_whose_family_it_is_and_the_others_in_it_but_can_remove_nobody()
    {
        Service.Get(Family, new FamilyInfo("member", true, "Ben", [new FamilyMemberInfo(null, "Cleo", Joined)], 5, null));

        var cut = Open();

        Assert.Contains("<strong>Ben</strong>'s family", cut.Markup);
        Assert.Equal("Joined 9 Mar 2026", cut.Find(".plan-users .muted").TextContent);
        Assert.DoesNotContain("Remove", cut.Find(".plan-users").TextContent);
        Assert.Contains("Leave this family", cut.Markup);
    }

    [Fact]
    public void An_owner_sees_the_seats_used_and_can_get_an_invite_link_while_there_is_room()
    {
        Service.Get(Family, Owned(null, true, "Cleo", "Dev"));
        var cut = Open();
        Assert.Equal("Members (2 of 5)", cut.FindAll("h2")[0].TextContent);

        Service.Get(Family, Owned("abc123", true, "Cleo", "Dev"));
        cut.Find("button.btn").Click();

        cut.WaitForAssertion(() => Assert.Equal($"{Device.PublicWebAddress}family/join/abc123", cut.Find(".list-link-url").GetAttribute("value")));
        Assert.Contains("POST identity/api/v1/me/family/invite", Service.Calls);
    }

    [Fact]
    public void An_owner_whose_plan_has_ended_is_told_the_family_gets_nothing_and_is_offered_no_invite()
    {
        Service.Get(Family, Owned(null, false, "Cleo"));

        var cut = Open();

        Assert.Contains("so your family gets nothing from it until you are", cut.Find(".notice").TextContent);
        Assert.Empty(cut.FindAll("button.btn"));
    }

    [Fact]
    public void Removing_a_member_asks_the_service_and_shows_who_is_left()
    {
        Service.Get(Family, Owned(null, true, "Cleo", "Dev"));
        var cut = Open();

        Service.Get(Family, Owned(null, true, "Dev"));
        cut.FindAll(".plan-users button")[0].Click();

        cut.WaitForAssertion(() => Assert.Equal(["Dev"], cut.FindAll(".plan-users .strong").Select(m => m.TextContent)));
        Assert.Contains("DELETE identity/api/v1/me/family/members/cleo", Service.Calls);
    }

    [Fact]
    public void Removing_a_member_shows_the_invite_link_that_replaced_the_one_they_joined_by()
    {
        Service.Get(Family, Owned("old111", true, "Cleo", "Dev"));
        var cut = Open();
        Assert.Equal($"{Device.PublicWebAddress}family/join/old111", cut.Find(".list-link-url").GetAttribute("value"));

        Service.Get(Family, Owned("new222", true, "Dev"));
        cut.FindAll(".plan-users button")[0].Click();

        cut.WaitForAssertion(() => Assert.Equal($"{Device.PublicWebAddress}family/join/new222", cut.Find(".list-link-url").GetAttribute("value")));
        Assert.Equal("Share link", cut.Find(".list-link .btn").TextContent);
    }

    [Fact]
    public void A_change_that_is_refused_says_so_and_leaves_the_family_as_it_was()
    {
        Service.Get(Family, Owned(null, true, "Cleo"));
        Service.Fails(HttpMethod.Delete, "identity/api/v1/me/family/members/cleo", HttpStatusCode.Conflict);
        var cut = Open();

        cut.Find(".plan-users button").Click();

        cut.WaitForElement("[role=alert]");
        Assert.Single(cut.FindAll(".plan-users li"));
    }

    [Fact]
    public void A_change_that_went_through_but_couldnt_be_read_back_still_says_the_page_is_out_of_date()
    {
        Service.Get(Family, Owned(null, true, "Cleo"));
        var cut = Open();

        // The removal answers; the read of the family after it doesn't.
        Service.Fails(HttpMethod.Get, Family);
        cut.Find(".plan-users button").Click();

        cut.WaitForElement("[role=alert]");
    }
}
