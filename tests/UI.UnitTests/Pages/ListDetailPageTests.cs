using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.UI.Components;
using TvTracker;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;
using TvTracker.UI.Services;

namespace UI.UnitTests.Pages;

/// <summary>
/// One of a member's own lists: its shows, and what they can do with it — rename it, take a show out, delete it,
/// share it on their profile or by a link.
/// </summary>
public class ListDetailPageTests : PageTests
{
    private const string Limits = "tracking/api/v1/lists/limits";

    private static readonly Guid Id = Guid.NewGuid(), Severance = Guid.NewGuid(), Andor = Guid.NewGuid();

    private static readonly string Path = $"tracking/api/v1/lists/{Id}", Link = $"tracking/api/v1/lists/{Id}/link";

    // A plan that may not share, and is held to it.
    private static readonly ListLimits NoSharing = new("free", null, ShareLists: false, 1, Enforced: true);

    private static ListItem Item(Guid show, string? title) => new(show, title, null, 0, DateTime.UtcNow);

    private static ListDetail Of(string name = "Weekend", string? description = null, bool shared = false, string? token = null, params ListItem[] items) =>
        new(Id, name, description, items, DateTime.UtcNow, shared, token);

    private NavigationManager Address => Services.GetRequiredService<NavigationManager>();

    /// <summary>
    /// The page, opened by a member once the list is in or has been found missing.
    /// </summary>
    private IRenderedComponent<ListDetailPage> Open(ListDetail? list = null)
    {
        SignIn();
        if (list is not null)
        {
            Service.Get(Path, list);
        }
        var cut = Render<ListDetailPage>(p => p.Add(x => x.Id, Id));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    private static IElement? Button(IRenderedComponent<ListDetailPage> cut, string text) => cut.FindAll("button").FirstOrDefault(b => Text(b) == text);

    private static List<string> Cards(IRenderedComponent<ListDetailPage> cut) => [.. cut.FindAll(".show-card-title").Select(t => t.TextContent)];

    [Fact]
    public void A_visitor_is_asked_to_sign_in_and_shown_no_list()
    {
        Service.Get(Path, Of(items: Item(Severance, "Severance")));

        var cut = Render<ListDetailPage>(p => p.Add(x => x.Id, Id));

        cut.WaitForAssertion(() => Assert.Contains("Sign in to see this.", cut.Markup));
        Assert.DoesNotContain("Weekend", cut.Markup);
        Assert.Empty(Cards(cut));
        Assert.Equal("lists", cut.Find("a").GetAttribute("href"));
    }

    [Fact]
    public void A_list_shows_its_name_what_it_is_for_and_its_shows_each_linked_to_its_page()
    {
        // A show the catalog copy has no title for yet is still a card.
        var cut = Open(Of("Weekend", "For slow Sundays", items: [Item(Severance, "Severance"), Item(Andor, null)]));

        Assert.Equal("Weekend", cut.Find("h1").TextContent);
        Assert.Contains("For slow Sundays", cut.FindAll("p").Select(Text));
        Assert.Equal(["Severance", "Show"], Cards(cut));
        Assert.Equal([$"shows/{Severance}", $"shows/{Andor}"], cut.FindAll("a.show-card").Select(a => a.GetAttribute("href")));
        Assert.DoesNotContain("This list is empty", cut.Markup);
    }

    [Fact]
    public void A_list_with_no_shows_says_how_to_add_some()
    {
        var cut = Open(Of());

        Assert.Contains("This list is empty. Add shows from their pages.", cut.Markup);
        Assert.Empty(Cards(cut));
        // No description, so no paragraph for one: the first thing under the name is what can be done with the list.
        Assert.Equal("actions", cut.Find("h1").NextElementSibling!.ClassName);
    }

    [Fact]
    public void A_list_that_doesnt_exist_says_so()
    {
        var cut = Open();

        Assert.Contains("This list doesn't exist.", cut.Markup);
        Assert.Empty(cut.FindAll("h1"));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void A_list_that_cant_be_read_says_so_and_trying_again_reads_it()
    {
        Service.Fails(HttpMethod.Get, Path);
        SignIn();
        var cut = Render<ListDetailPage>(p => p.Add(x => x.Id, Id));
        var alert = cut.WaitForElement("[role=alert]");
        Assert.StartsWith("Something went wrong on our side. Please try again.", Text(alert), StringComparison.Ordinal);

        Service.Get(Path, Of(items: Item(Severance, "Severance")));
        alert.QuerySelector("button")!.Click();

        cut.WaitForAssertion(() => Assert.Equal(["Severance"], Cards(cut)));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_list_that_cant_be_read_isnt_said_to_be_loading_still()
    {
        Service.Fails(HttpMethod.Get, Path);
        SignIn();

        var cut = Render<ListDetailPage>(p => p.Add(x => x.Id, Id));

        cut.WaitForElement("[role=alert]");
        Assert.DoesNotContain("Loading…", cut.Markup);
    }

    [Fact]
    public void Without_a_connection_the_page_says_so()
    {
        Service.Unreachable = true;
        SignIn();

        var cut = Render<ListDetailPage>(p => p.Add(x => x.Id, Id));

        Assert.StartsWith(ErrorNotice.CantConnect, Text(cut.WaitForElement("[role=alert]")), StringComparison.Ordinal);
    }

    [Fact]
    public void Renaming_starts_from_the_name_and_description_it_has_and_saves_what_was_typed()
    {
        var cut = Open(Of("Weekend", "For slow Sundays", shared: true, items: Item(Severance, "Severance")));

        Button(cut, "Rename")!.Click();

        Assert.Equal("Weekend", cut.Find("input[aria-label=Name]").GetAttribute("value"));
        Assert.Equal("For slow Sundays", cut.Find("textarea[aria-label=Description]").GetAttribute("value"));
        Assert.Empty(cut.FindAll("h1"));
        // Its shows stay in view while it is renamed.
        Assert.Equal(["Severance"], Cards(cut));

        Service.Get(Path, Of("Sundays", "Slow ones", shared: true, items: Item(Severance, "Severance")));
        cut.Find("input[aria-label=Name]").Input("Sundays");
        cut.Find("textarea[aria-label=Description]").Input("Slow ones");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal("Sundays", cut.Find("h1").TextContent));
        // Whether it is shared is left as it is.
        Assert.Equal(["""{"name":"Sundays","description":"Slow ones","shared":null}"""], Service.Sent(HttpMethod.Put, Path));
        Assert.Contains("Slow ones", cut.FindAll("p").Select(Text));
        Assert.Empty(cut.FindAll("form"));
    }

    [Fact]
    public void Cancelling_a_rename_sends_nothing_and_the_next_one_starts_from_the_lists_name_again()
    {
        var cut = Open(Of("Weekend"));
        Button(cut, "Rename")!.Click();
        cut.Find("input[aria-label=Name]").Input("Sundays");

        Button(cut, "Cancel")!.Click();

        Assert.Equal("Weekend", cut.Find("h1").TextContent);
        Assert.Empty(Service.Sent(HttpMethod.Put, Path));
        Button(cut, "Rename")!.Click();
        Assert.Equal("Weekend", cut.Find("input[aria-label=Name]").GetAttribute("value"));
    }

    [Fact]
    public void A_rename_that_fails_says_so_and_keeps_what_was_typed()
    {
        Service.Fails(HttpMethod.Put, Path);
        var cut = Open(Of("Weekend"));
        Button(cut, "Rename")!.Click();
        cut.Find("input[aria-label=Name]").Input("Sundays");

        cut.Find("form").Submit();

        cut.WaitForElement("[role=alert]");
        Assert.Equal("Sundays", cut.Find("input[aria-label=Name]").GetAttribute("value"));
        Assert.Empty(cut.FindAll("h1"));
    }

    [Fact]
    public void A_name_the_service_refuses_is_refused_in_its_words()
    {
        Service.On(HttpMethod.Put, Path, _ => TvTracker.Tests.StandInHttp.Json("""{"errors":{"name":["A list needs a name."]}}""", System.Net.HttpStatusCode.BadRequest));
        var cut = Open(Of("Weekend"));
        Button(cut, "Rename")!.Click();
        cut.Find("input[aria-label=Name]").Input("");

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal(["A list needs a name."], Alerts(cut)));
    }

    [Fact]
    public void Removing_a_show_takes_it_off_the_list()
    {
        var cut = Open(Of(items: [Item(Severance, "Severance"), Item(Andor, "Andor")]));
        Service.Get(Path, Of(items: Item(Andor, "Andor")));

        cut.FindAll(".card-with-action button")[0].Click();

        cut.WaitForAssertion(() => Assert.Equal(["Andor"], Cards(cut)));
        Assert.Contains($"DELETE {Path}/items/{Severance}", Service.Calls);
        Assert.DoesNotContain($"DELETE {Path}/items/{Andor}", Service.Calls);
    }

    [Fact]
    public void A_show_that_cant_be_removed_stays_and_the_page_says_so()
    {
        Service.Fails(HttpMethod.Delete, $"{Path}/items/{Severance}");
        var cut = Open(Of(items: Item(Severance, "Severance")));

        Button(cut, "Remove")!.Click();

        cut.WaitForElement("[role=alert]");
        Assert.Equal(["Severance"], Cards(cut));
    }

    [Fact]
    public void A_list_that_cant_be_read_again_after_a_show_is_removed_says_so()
    {
        var cut = Open(Of(items: [Item(Severance, "Severance"), Item(Andor, "Andor")]));
        Service.Fails(HttpMethod.Get, Path);

        cut.FindAll(".card-with-action button")[0].Click();

        cut.WaitForAssertion(() => Assert.Contains($"DELETE {Path}/items/{Severance}", Service.Calls));
        cut.WaitForElement("[role=alert]");
    }

    [Fact]
    public void Deleting_the_list_goes_back_to_the_lists()
    {
        var cut = Open(Of());

        Button(cut, "Delete list")!.Click();

        cut.WaitForAssertion(() => Assert.Equal("lists", Address.ToBaseRelativePath(Address.Uri)));
        Assert.Contains($"DELETE {Path}", Service.Calls);
    }

    [Fact]
    public void A_list_that_cant_be_deleted_stays_open_and_the_page_says_so()
    {
        Service.Fails(HttpMethod.Delete, Path);
        var cut = Open(Of());

        Button(cut, "Delete list")!.Click();

        cut.WaitForElement("[role=alert]");
        Assert.Equal("", Address.ToBaseRelativePath(Address.Uri));
        Assert.Equal("Weekend", cut.Find("h1").TextContent);
    }

    [Fact]
    public void Without_the_flags_a_list_cant_be_shared_on_a_profile_or_by_a_link()
    {
        var cut = Open(Of(shared: true, token: "abc"));

        Assert.Equal("Weekend", cut.Find("h1").TextContent);
        Assert.Empty(cut.FindAll("input"));
        Assert.DoesNotContain("Share on your profile", cut.Markup);
        Assert.DoesNotContain("link", cut.Find(".actions").ParentElement!.TextContent.Replace("Delete list", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Ticking_share_shares_the_list_on_the_members_profile_under_the_name_it_has()
    {
        FlagsOn.Add(FeatureFlags.Social);
        var cut = Open(Of("Weekend", "For slow Sundays"));
        var box = cut.WaitForElement("input[type=checkbox]");
        Assert.False(box.HasAttribute("checked"));
        Assert.Contains("Share on your profile", Text(box.ParentElement!));
        Service.Get(Path, Of("Weekend", "For slow Sundays", shared: true));

        box.Change(true);

        cut.WaitForAssertion(() => Assert.True(cut.Find("input[type=checkbox]").HasAttribute("checked")));
        Assert.Equal(["""{"name":"Weekend","description":"For slow Sundays","shared":true}"""], Service.Sent(HttpMethod.Put, Path));
    }

    [Fact]
    public void Unticking_share_takes_the_list_off_the_profile_whatever_the_plan()
    {
        FlagsOn.Add(FeatureFlags.Social);
        Service.Get(Limits, NoSharing);
        var cut = Open(Of(shared: true));
        var box = cut.WaitForElement("input[type=checkbox]");
        // Shared before the plan stopped allowing it: still shared, and it can still be taken back.
        Assert.True(box.HasAttribute("checked"));
        Assert.False(box.HasAttribute("disabled"));
        Assert.DoesNotContain("See plans", cut.Markup);
        Service.Get(Path, Of());

        box.Change(false);

        cut.WaitForAssertion(() => Assert.True(cut.Find("input[type=checkbox]").HasAttribute("disabled")));
        Assert.Equal(["""{"name":"Weekend","description":null,"shared":false}"""], Service.Sent(HttpMethod.Put, Path));
    }

    [Fact]
    public void A_plan_that_cant_share_has_the_box_greyed_and_says_which_plan_can()
    {
        FlagsOn.Add(FeatureFlags.Social);
        Service.Get(Limits, NoSharing);

        var cut = Open(Of());

        Assert.True(cut.WaitForElement("input[type=checkbox]").HasAttribute("disabled"));
        var note = cut.Find(".plan-note");
        Assert.Equal("Sharing lists is part of Pro. See plans", Text(note));
        Assert.Equal("settings/plan", note.QuerySelector("a")!.GetAttribute("href"));
    }

    [Fact]
    public void A_plan_whose_limits_arent_enforced_or_arent_known_can_share()
    {
        FlagsOn.Add(FeatureFlags.Social);
        Service.Get(Limits, NoSharing with { Enforced = false });

        var cut = Open(Of());

        Assert.False(cut.WaitForElement("input[type=checkbox]").HasAttribute("disabled"));
        Assert.Empty(cut.FindAll(".plan-note"));
    }

    [Fact]
    public void Getting_a_link_makes_one_and_shows_its_address_on_the_public_site()
    {
        FlagsOn.Add(FeatureFlags.ListLinks);
        var cut = Open(Of());
        var get = cut.WaitForElement(".list-link button");
        Assert.Equal("Get a link", Text(get));
        Assert.Contains("Anyone you send it to can see the list, without signing in.", Text(cut.Find(".list-link")));
        Service.Get(Path, Of(token: "abc123"));

        get.Click();

        var address = cut.WaitForElement("input[aria-label=\"The list's link\"]");
        Assert.Equal("https://tv.example/l/abc123", address.GetAttribute("value"));
        Assert.True(address.HasAttribute("readonly"));
        Assert.Contains($"POST {Link}", Service.Calls);
        Assert.Contains("Anyone with the link can see this list:", Text(cut.Find(".list-link")));
        Assert.Null(Button(cut, "Get a link"));
    }

    [Fact]
    public void A_link_that_cant_be_made_says_so_and_none_is_shown()
    {
        FlagsOn.Add(FeatureFlags.ListLinks);
        Service.Fails(HttpMethod.Post, Link);
        var cut = Open(Of());

        cut.WaitForElement(".list-link button").Click();

        cut.WaitForElement("[role=alert]");
        Assert.NotNull(Button(cut, "Get a link"));
        Assert.Empty(cut.FindAll(".list-link input"));
    }

    [Fact]
    public void Turning_the_link_off_ends_it_and_offers_a_new_one()
    {
        FlagsOn.Add(FeatureFlags.ListLinks);
        var cut = Open(Of(token: "abc123"));
        cut.WaitForElement(".list-link input");
        Service.Get(Path, Of());

        Button(cut, "Turn off link")!.Click();

        cut.WaitForAssertion(() => Assert.NotNull(Button(cut, "Get a link")));
        Assert.Contains($"DELETE {Link}", Service.Calls);
        Assert.Empty(cut.FindAll(".list-link input"));
    }

    [Fact]
    public void A_plan_that_cant_share_is_offered_no_link_but_keeps_and_can_end_the_one_it_has()
    {
        FlagsOn.Add(FeatureFlags.ListLinks);
        Service.Get(Limits, NoSharing);
        var cut = Open(Of(token: "abc123"));
        cut.WaitForElement(".list-link input");
        Service.Get(Path, Of());

        Button(cut, "Turn off link")!.Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".list-link input")));
        Assert.Null(Button(cut, "Get a link"));
        Assert.Equal("", Text(cut.Find(".list-link")));
    }

    [Fact]
    public void A_link_the_device_didnt_copy_isnt_said_to_be_copied()
    {
        FlagsOn.Add(FeatureFlags.ListLinks);
        var cut = Open(Of(token: "abc123"));

        cut.WaitForElement(".list-link button").Click();

        Assert.NotNull(Button(cut, "Share link"));
        Assert.Null(Button(cut, "Copied"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_change_kept_when_the_session_ended_comes_back_on_its_own_list_only(bool movedOnFirst)
    {
        var other = Guid.NewGuid();
        Service.Get($"tracking/api/v1/lists/{other}", Of("Another") with { Id = other });
        Device.Drafts[$"list:{Id}"] = System.Text.Json.JsonSerializer.Serialize(new { UserId = "ann", Form = new ListDraft("Winter", null) });
        var browser = new TaskCompletionSource();
        Device.DraftsReady = browser.Task;
        var cut = Open(Of());

        if (movedOnFirst)
        {
            cut.Render(p => p.Add(x => x.Id, other));
            cut.WaitForAssertion(() => Assert.Equal("Another", cut.Find("h1").TextContent));
        }
        await cut.InvokeAsync(browser.SetResult);

        if (movedOnFirst)
        {
            cut.WaitForAssertion(() => Assert.Empty(Device.Drafts));
            Assert.Empty(cut.FindAll("input[aria-label=Name]"));
            return;
        }
        cut.WaitForAssertion(() => Assert.Equal("Winter", cut.Find("input[aria-label=Name]").GetAttribute("value")));
        // Nor does the form go along to the next list.
        cut.Render(p => p.Add(x => x.Id, other));
        cut.WaitForAssertion(() => Assert.Equal("Another", cut.Find("h1").TextContent));
        Assert.Empty(cut.FindAll("input[aria-label=Name]"));
    }
}
