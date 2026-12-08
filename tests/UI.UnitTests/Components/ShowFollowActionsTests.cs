using System.Net;
using AngleSharp.Dom;
using Bunit;
using TvTracker.IntegrationEvents;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using TvTracker.UI.Services;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// What a member does with a show from its page: follow it or plan to, change its status, unfollow, mute its
/// notifications and put it in a list. The page holds the follow and the mute and says what was refused; the
/// actions send the change and hand the page what it became.
/// </summary>
public class ShowFollowActionsTests : PageTests
{
    private static readonly Guid Friends = Guid.Parse("50000000-0000-0000-0000-000000000001");
    private static readonly Guid Frasier = Guid.Parse("50000000-0000-0000-0000-000000000002");
    private static readonly Guid Comedies = Guid.Parse("70000000-0000-0000-0000-000000000001");
    private static readonly Guid Rewatch = Guid.Parse("70000000-0000-0000-0000-000000000002");
    private static readonly string FollowPath = $"tracking/api/v1/follows/{Friends}";
    private static readonly string MutePath = $"notifications/api/v1/shows/{Friends}/preferences";
    private const string Failed = "Something went wrong on our side. Please try again.";

    private static readonly ShowDetail Show = ShowOf(Friends, "Friends");

    private static readonly Follow Following = new(Friends, "Friends", "https://posters.example/friends.jpg", ShowStatus.Ended, WatchStatus.Watching, 3, 236, DateTime.UnixEpoch);

    private static readonly ListSummary[] Lists =
        [new(Comedies, "Comedies", null, 4, DateTime.UnixEpoch), new(Rewatch, "To rewatch", null, 0, DateTime.UnixEpoch)];

    /// <summary>
    /// What the page was handed, in order: each follow as it became (null for unfollowed), and each mute.
    /// </summary>
    private readonly List<Follow?> follows = [];
    private readonly List<bool> mutes = [];

    /// <summary>
    /// What the page would say of the last change: why it was refused, or nothing.
    /// </summary>
    private string? error;

    private static ShowDetail ShowOf(Guid id, string title) =>
        new(id, title, null, "https://posters.example/friends.jpg", null, null, ShowStatus.Ended, null, [], [], [], "US", [], null, null, null);

    /// <summary>
    /// Runs a change as the show's page does.
    /// </summary>
    private async Task RunAsync(Func<Task> change)
    {
        error = null;
        error = await ApiCall.TryAsync(change);
    }

    private IRenderedComponent<ShowFollowActions> Open(Follow? follow = null, bool muted = false, IReadOnlyList<ListSummary>? lists = null, string? from = null) =>
        Render<ShowFollowActions>(p => p
            .Add(x => x.Show, Show)
            .Add(x => x.Follow, follow)
            .Add(x => x.FollowChanged, follows.Add)
            .Add(x => x.Muted, muted)
            .Add(x => x.MutedChanged, mutes.Add)
            .Add(x => x.Lists, lists)
            .Add(x => x.From, from)
            .Add(x => x.Run, RunAsync));

    private static IElement Button(IRenderedComponent<ShowFollowActions> cut, string says) =>
        cut.FindAll("button").Single(b => Text(b) == says);

    private static IElement Status(IRenderedComponent<ShowFollowActions> cut) => cut.Find("label select");

    private static IElement Mute(IRenderedComponent<ShowFollowActions> cut) => cut.Find("input[type=checkbox]");

    private static IElement AddToList(IRenderedComponent<ShowFollowActions> cut) => cut.Find("select[aria-label='Add to list']");

    [Fact]
    public void A_show_not_followed_can_be_followed_or_planned()
    {
        var cut = Open();

        Assert.Equal(["Follow", "Plan to watch"], Texts(cut, "button"));
        Assert.Empty(cut.FindAll("select"));
        Assert.Empty(cut.FindAll("input"));
        Assert.Empty(Service.Calls);
    }

    [Fact]
    public void Follow_sends_it_as_watching_and_hands_the_page_the_follow_the_service_answered()
    {
        Service.On(HttpMethod.Post, FollowPath, _ => Service.Json(Following));
        var cut = Open();

        Button(cut, "Follow").Click();

        cut.WaitForAssertion(() => Assert.Equal([Following], follows));
        Assert.Equal(["""{"status":0}"""], Service.Sent(HttpMethod.Post, FollowPath));
        Assert.Equal("", Service.Http.Requests.Single().Url.Query);
        Assert.Null(error);
    }

    [Fact]
    public void Plan_to_watch_sends_it_as_planned()
    {
        Service.On(HttpMethod.Post, FollowPath, _ => Service.Json(Following with { Status = WatchStatus.PlanToWatch }));
        var cut = Open();

        Button(cut, "Plan to watch").Click();

        cut.WaitForAssertion(() => Assert.Equal(WatchStatus.PlanToWatch, Assert.Single(follows)?.Status));
        Assert.Equal(["""{"status":1}"""], Service.Sent(HttpMethod.Post, FollowPath));
    }

    [Fact]
    public void A_follow_from_a_tools_results_says_which_tool()
    {
        var cut = Open(from: FollowSources.Blend);

        Button(cut, "Follow").Click();

        cut.WaitForAssertion(() => Assert.Single(follows));
        Assert.Equal("?from=blend", Service.Http.Requests.Single().Url.Query);
    }

    [Fact]
    public void A_follow_the_service_answers_with_nothing_is_made_up_from_the_show()
    {
        var cut = Open();

        Button(cut, "Plan to watch").Click();

        cut.WaitForAssertion(() => Assert.Single(follows));
        var follow = follows[0]!;
        Assert.Equal((Friends, "Friends", "https://posters.example/friends.jpg", ShowStatus.Ended, WatchStatus.PlanToWatch, 0, 0),
            (follow.ShowId, follow.Title, follow.PosterUrl, follow.ShowStatus, follow.Status, follow.WatchedCount, follow.AiredCount));
    }

    [Fact]
    public void A_follow_the_service_refuses_tells_the_page_why_and_hands_it_no_follow()
    {
        Service.On(HttpMethod.Post, FollowPath, _ => new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent("""{"detail":"Your plan follows up to 25 shows."}""")
        });
        var cut = Open();

        Button(cut, "Follow").Click();

        cut.WaitForAssertion(() => Assert.Equal("Your plan follows up to 25 shows.", error));
        Assert.Empty(follows);
        Assert.Equal(["Follow", "Plan to watch"], Texts(cut, "button"));
    }

    [Fact]
    public void A_follow_that_failed_can_be_made_again()
    {
        Service.Fails(HttpMethod.Post, FollowPath);
        var cut = Open();
        Button(cut, "Follow").Click();
        cut.WaitForAssertion(() => Assert.Equal(Failed, error));

        Service.On(HttpMethod.Post, FollowPath, _ => Service.Json(Following));
        Button(cut, "Follow").Click();

        cut.WaitForAssertion(() => Assert.Equal([Following], follows));
        Assert.Null(error);
    }

    [Fact]
    public void A_show_followed_has_its_status_an_unfollow_and_a_mute()
    {
        var cut = Open(Following with { Status = WatchStatus.Paused });

        Assert.Equal("Paused", Status(cut).GetAttribute("value"));
        Assert.Equal(["Watching", "Plan to watch", "Completed", "Paused", "Stopped"], Status(cut).QuerySelectorAll("option").Select(Text));
        Assert.Equal(["Unfollow"], Texts(cut, "button"));
        Assert.Equal("Mute notifications", Text(Mute(cut).ParentElement!));
        Assert.False(Mute(cut).HasAttribute("checked"));
    }

    [Fact]
    public void A_muted_show_has_its_mute_ticked()
    {
        var cut = Open(Following, muted: true);

        Assert.True(Mute(cut).HasAttribute("checked"));
    }

    [Fact]
    public void Changing_the_status_sends_it_and_hands_the_page_the_follow_the_service_answered()
    {
        Service.On(HttpMethod.Put, $"{FollowPath}/status", _ => Service.Json(Following with { Status = WatchStatus.Completed, WatchedCount = 236 }));
        var cut = Open(Following);

        Status(cut).Change("Completed");

        cut.WaitForAssertion(() => Assert.Equal([Following with { Status = WatchStatus.Completed, WatchedCount = 236 }], follows));
        Assert.Equal(["""{"status":2}"""], Service.Sent(HttpMethod.Put, $"{FollowPath}/status"));
    }

    [Fact]
    public void A_status_the_service_answers_with_nothing_is_the_follow_as_it_was_with_the_new_status()
    {
        var cut = Open(Following);

        Status(cut).Change("Stopped");

        cut.WaitForAssertion(() => Assert.Equal([Following with { Status = WatchStatus.Stopped }], follows));
    }

    [Fact]
    public void A_status_the_service_fails_tells_the_page_and_hands_it_no_change()
    {
        Service.Fails(HttpMethod.Put, $"{FollowPath}/status");
        var cut = Open(Following);

        Status(cut).Change("Paused");

        cut.WaitForAssertion(() => Assert.Equal(Failed, error));
        Assert.Empty(follows);
    }

    [Fact]
    public void Unfollow_sends_it_and_hands_the_page_no_follow()
    {
        var cut = Open(Following);

        Button(cut, "Unfollow").Click();

        cut.WaitForAssertion(() => Assert.Equal([null], follows));
        Assert.Equal([$"DELETE {FollowPath}"], Service.Calls);
    }

    [Fact]
    public void An_unfollow_the_service_fails_tells_the_page_and_leaves_the_follow()
    {
        Service.Fails(HttpMethod.Delete, FollowPath);
        var cut = Open(Following);

        Button(cut, "Unfollow").Click();

        cut.WaitForAssertion(() => Assert.Equal(Failed, error));
        Assert.Empty(follows);
    }

    [Fact]
    public void Muting_and_unmuting_are_sent_and_handed_to_the_page()
    {
        var cut = Open(Following);

        Mute(cut).Change(true);
        Mute(cut).Change(false);

        cut.WaitForAssertion(() => Assert.Equal(["""{"muted":true}""", """{"muted":false}"""], Service.Sent(HttpMethod.Put, MutePath)));
        Assert.Equal([true, false], mutes);
        Assert.Null(error);
    }

    [Fact]
    public void A_mute_the_service_fails_tells_the_page_and_leaves_the_show_as_it_was()
    {
        Service.Fails(HttpMethod.Put, MutePath);
        var cut = Open(Following);

        Mute(cut).Change(true);

        cut.WaitForAssertion(() => Assert.Equal(Failed, error));
        // The page isn't left holding a mute the service never took.
        Assert.False(mutes[^1]);
    }

    [Fact]
    public void A_member_with_no_lists_has_none_to_add_to()
    {
        Assert.Empty(Open(Following, lists: []).FindAll("select[aria-label='Add to list']"));
        Assert.Empty(Open(Following, lists: null).FindAll("select[aria-label='Add to list']"));
    }

    [Fact]
    public void A_members_lists_are_offered_whether_or_not_the_show_is_followed()
    {
        var cut = Open(lists: Lists);

        Assert.Equal(["Add to list…", "Comedies", "To rewatch"], AddToList(cut).QuerySelectorAll("option").Select(Text));
    }

    [Fact]
    public void Choosing_a_list_adds_the_show_to_it_and_says_so()
    {
        var cut = Open(Following, lists: Lists);

        AddToList(cut).Change(Rewatch.ToString());

        cut.WaitForAssertion(() => Assert.Equal("Added to To rewatch.", Text(cut.Find("span.muted.small"))));
        Assert.Equal([$$"""{"showId":"{{Friends}}"}"""], Service.Sent(HttpMethod.Post, $"tracking/api/v1/lists/{Rewatch}/items"));
        Assert.Null(error);
    }

    [Fact]
    public void Choosing_no_list_sends_nothing()
    {
        var cut = Open(Following, lists: Lists);

        AddToList(cut).Change("");

        Assert.Empty(Service.Calls);
        Assert.Empty(cut.FindAll("span.muted.small"));
    }

    [Fact]
    public void A_list_the_show_can_not_be_added_to_tells_the_page_and_does_not_say_it_was_added()
    {
        Service.On(HttpMethod.Post, $"tracking/api/v1/lists/{Comedies}/items", _ => new HttpResponseMessage(HttpStatusCode.Conflict)
        {
            Content = new StringContent("""{"detail":"A list holds up to 100 shows."}""")
        });
        var cut = Open(Following, lists: Lists);

        AddToList(cut).Change(Comedies.ToString());

        cut.WaitForAssertion(() => Assert.Equal("A list holds up to 100 shows.", error));
        Assert.Empty(cut.FindAll("span.muted.small"));
    }

    [Fact]
    public void An_add_that_fails_does_not_leave_the_last_one_said_as_added()
    {
        Service.Fails(HttpMethod.Post, $"tracking/api/v1/lists/{Comedies}/items");
        var cut = Open(Following, lists: Lists);
        AddToList(cut).Change(Rewatch.ToString());
        cut.WaitForElement("span.muted.small");

        AddToList(cut).Change(Comedies.ToString());

        cut.WaitForAssertion(() => Assert.Equal(Failed, error));
        Assert.Empty(cut.FindAll("span.muted.small"));
    }

    [Fact]
    public void Another_show_in_the_same_place_does_not_say_the_last_one_was_added()
    {
        var cut = Open(Following, lists: Lists);
        AddToList(cut).Change(Rewatch.ToString());
        cut.WaitForElement("span.muted.small");

        cut.Render(p => p.Add(x => x.Show, ShowOf(Frasier, "Frasier")).Add(x => x.Follow, null));

        Assert.Empty(cut.FindAll("span.muted.small"));
    }

    [Fact]
    public void A_follow_made_after_the_session_ended_tells_the_page_to_sign_in_again()
    {
        Service.Fails(HttpMethod.Post, FollowPath, HttpStatusCode.Unauthorized);
        var cut = Open();

        Button(cut, "Follow").Click();

        cut.WaitForAssertion(() => Assert.Equal("Your session has ended. Please sign in again.", error));
    }
}
