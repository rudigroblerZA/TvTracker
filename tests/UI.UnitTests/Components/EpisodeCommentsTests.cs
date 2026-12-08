using System.Net;
using AngleSharp.Dom;
using Bunit;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// An episode's comments: kept back from someone who hasn't watched it until they ask, spoilers hidden until asked
/// for, a box to write one in (words, emoji or a GIF), the reader's own to edit and delete, and anyone else's to flag.
/// </summary>
public class EpisodeCommentsTests : PageTests
{
    private static readonly Guid Episode = Guid.Parse("e0000000-0000-0000-0000-000000000001");
    private static readonly Guid Show = Guid.Parse("50000000-0000-0000-0000-000000000001");
    private static readonly string CommentsPath = $"ratings/api/v1/episodes/{Episode}/comments";
    private const string Kept = "reveal=false&includeSpoilers=false";
    private const string Revealed = "reveal=true&includeSpoilers=false";
    private const string WithSpoilers = "reveal=true&includeSpoilers=true";
    private const string GifModule = "./_content/TvTracker.UI/gifs.js";

    private static readonly GifSettings Gifs = new("a-key", "pg-13");
    private static readonly GifPicture Popcorn = new("g1", "Popcorn", "https://media.giphy.test/g1.gif", 200, 150);

    /// <summary>
    /// What the section told the page went wrong, in order; null is "nothing, any more".
    /// </summary>
    private readonly List<string?> said = [];

    private IRenderedComponent<EpisodeComments> Open(bool? watched = true) => Render<EpisodeComments>(p => p
        .Add(x => x.EpisodeId, Episode)
        .Add(x => x.ShowId, Show)
        .Add(x => x.Watched, watched)
        .Add(x => x.OnError, said.Add));

    /// <summary>
    /// The section opened on <paramref name="comments"/>, once they are listed.
    /// </summary>
    private IRenderedComponent<EpisodeComments> OpenOn(params Comment[] comments)
    {
        Service.Get(CommentsPath, Page(comments));
        var cut = Open();
        cut.WaitForElement("ul.comments");
        return cut;
    }

    private static CommentsPage Page(params Comment[] comments) => new(HiddenUntilWatched: false, comments.Length, comments);

    private static Guid IdOf(int n) => Guid.Parse($"c0000000-0000-0000-0000-{n:000000000000}");

    /// <summary>
    /// A comment written five minutes ago, and a little: not on the turn of a minute.
    /// </summary>
    private static Comment By(string name, string? text, int n = 1, bool mine = false, bool spoiler = false) =>
        new(IdOf(n), name, text, spoiler, mine, DateTime.UtcNow.AddMinutes(-5.5));

    private static string PathOf(int n) => $"ratings/api/v1/comments/{IdOf(n)}";

    private static IElement Button(IRenderedComponent<EpisodeComments> cut, string says) =>
        cut.FindAll("button").Single(b => Text(b) == says);

    private static IElement Box(IRenderedComponent<EpisodeComments> cut) => cut.Find("textarea[aria-label=Comment]");

    private static IElement NewComment(IRenderedComponent<EpisodeComments> cut) => cut.Find("form.comment-form:not(.comment-edit)");

    [Fact]
    public void Until_the_page_knows_whether_the_episode_was_watched_nothing_is_asked_for()
    {
        var cut = Open(watched: null);

        Assert.Equal("Loading…", Text(cut.Find("p.muted")));
        Assert.Empty(Service.Calls);
    }

    [Fact]
    public void An_episode_not_watched_has_its_comments_kept_back_and_says_how_many_there_are()
    {
        Service.Get(CommentsPath, new CommentsPage(HiddenUntilWatched: true, 3, []));

        var cut = Open(watched: false);

        cut.WaitForAssertion(() => Assert.Equal("3 comments hidden to avoid spoilers until you've watched this episode.", Text(cut.Find(".panel p"))));
        Assert.Equal([Kept], Service.Queries(CommentsPath));
        Assert.Empty(cut.FindAll("form"));
    }

    [Fact]
    public void One_comment_kept_back_is_not_counted_as_several()
    {
        Service.Get(CommentsPath, new CommentsPage(HiddenUntilWatched: true, 1, []));

        var cut = Open(watched: false);

        cut.WaitForAssertion(() => Assert.Equal("1 comment hidden to avoid spoilers until you've watched this episode.", Text(cut.Find(".panel p"))));
    }

    [Fact]
    public void Show_anyway_asks_for_them_revealed_and_lists_them()
    {
        Service.Get(CommentsPath, new CommentsPage(HiddenUntilWatched: true, 1, []));
        Service.Get($"{CommentsPath}?{Revealed}", Page(By("Sam", "What an ending")));
        var cut = Open(watched: false);
        cut.WaitForElement(".panel");

        Button(cut, "Show anyway").Click();

        cut.WaitForAssertion(() => Assert.Equal(["What an ending"], Texts(cut, ".comment-text")));
        Assert.Equal([Kept, Revealed], Service.Queries(CommentsPath));
    }

    [Fact]
    public void Show_anyway_that_fails_tells_the_page_and_works_when_asked_again()
    {
        Service.Get(CommentsPath, new CommentsPage(HiddenUntilWatched: true, 1, []));
        Service.Fails(HttpMethod.Get, $"{CommentsPath}?{Revealed}");
        var cut = Open(watched: false);
        cut.WaitForElement(".panel");

        Button(cut, "Show anyway").Click();

        cut.WaitForAssertion(() => Assert.Equal("Something went wrong on our side. Please try again.", said.LastOrDefault()));
        Assert.Equal("1 comment hidden to avoid spoilers until you've watched this episode.", Text(cut.Find(".panel p")));

        Service.Get($"{CommentsPath}?{Revealed}", Page(By("Sam", "What an ending")));
        Button(cut, "Show anyway").Click();

        cut.WaitForAssertion(() => Assert.Equal(["What an ending"], Texts(cut, ".comment-text")));
        Assert.Null(said[^1]);
    }

    [Fact]
    public void A_watched_episode_has_its_comments_asked_for_revealed_with_who_wrote_each_and_when()
    {
        Service.Get(CommentsPath, Page(By("Sam", "What an ending"), By("Thandi", "Saw it coming", 2)));

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal(["What an ending", "Saw it coming"], Texts(cut, ".comment-text")));
        Assert.Equal(["Sam · 5 min ago", "Thandi · 5 min ago"], Texts(cut, "ul.comments li > div.muted"));
        Assert.Equal([Revealed], Service.Queries(CommentsPath));
        Assert.Empty(said);
    }

    [Fact]
    public void An_episode_marked_watched_while_the_page_is_open_has_its_comments_asked_for_again()
    {
        Service.Get(CommentsPath, new CommentsPage(HiddenUntilWatched: true, 1, []));
        Service.Get($"{CommentsPath}?{Revealed}", Page(By("Sam", "What an ending")));
        var cut = Open(watched: false);
        cut.WaitForElement(".panel");

        cut.Render(p => p.Add(x => x.Watched, true));

        cut.WaitForAssertion(() => Assert.Equal(["What an ending"], Texts(cut, ".comment-text")));
        Assert.Equal([Kept, Revealed], Service.Queries(CommentsPath));
    }

    [Fact]
    public void An_episode_the_service_has_nothing_about_has_no_comments_and_a_box_to_write_the_first()
    {
        var cut = Open();

        cut.WaitForElement("form");
        Assert.Empty(cut.FindAll("ul.comments li"));
        Assert.Equal("What did you think? Words, emoji or a GIF.", Box(cut).GetAttribute("placeholder"));
    }

    [Fact]
    public void An_edited_comment_says_so_and_one_never_edited_does_not()
    {
        var cut = OpenOn(By("Sam", "What an ending") with { EditedAtUtc = DateTime.UtcNow.AddMinutes(-2.5) }, By("Thandi", "Saw it coming", 2));

        Assert.Equal(["Sam · 5 min ago · edited", "Thandi · 5 min ago"], Texts(cut, "ul.comments li > div.muted"));
        Assert.Equal("Edited 2 min ago", cut.Find("ul.comments li span[title]").GetAttribute("title"));
    }

    [Fact]
    public void A_spoiler_is_hidden_until_asked_for_and_marked_as_one_once_shown()
    {
        Service.Get(CommentsPath, Page(By("Sam", null, spoiler: true), By("Thandi", "Saw it coming", 2)));
        Service.Get($"{CommentsPath}?{WithSpoilers}", Page(By("Sam", "It was the twin", spoiler: true), By("Thandi", "Saw it coming", 2)));
        var cut = Open();
        cut.WaitForElement("ul.comments");
        Assert.Equal("Spoiler hidden", Text(cut.Find("ul.comments em")));
        Assert.Equal(["Saw it coming"], Texts(cut, ".comment-text"));

        Button(cut, "Show spoilers").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Spoiler It was the twin", "Saw it coming"], Texts(cut, ".comment-text")));
        Assert.Equal([Revealed, WithSpoilers], Service.Queries(CommentsPath));
        Assert.Empty(cut.FindAll("ul.comments em"));
        Assert.DoesNotContain("Show spoilers", Texts(cut, "button"));
    }

    [Fact]
    public void With_no_spoiler_hidden_there_is_nothing_to_show_them_with()
    {
        var cut = OpenOn(By("Sam", "It was the twin", spoiler: true));

        Assert.DoesNotContain("Show spoilers", Texts(cut, "button"));
    }

    [Fact]
    public void Show_spoilers_that_fails_tells_the_page_and_leaves_the_comments_as_they_were()
    {
        Service.Get(CommentsPath, Page(By("Sam", null, spoiler: true)));
        Service.Fails(HttpMethod.Get, $"{CommentsPath}?{WithSpoilers}");
        var cut = Open();
        cut.WaitForElement("ul.comments");

        Button(cut, "Show spoilers").Click();

        cut.WaitForAssertion(() => Assert.Equal("Something went wrong on our side. Please try again.", said.LastOrDefault()));
        Assert.Equal("Spoiler hidden", Text(cut.Find("ul.comments em")));
    }

    [Fact]
    public void The_readers_own_comment_can_be_edited_and_deleted_and_anyone_elses_flagged()
    {
        var cut = OpenOn(By("Ann", "Mine", mine: true), By("Sam", "His", 2), By("Thandi", "Hers", 3) with { FlaggedByMe = true });

        var under = cut.FindAll("ul.comments .insight-meta");
        Assert.Equal(["Edit", "Delete"], under[0].QuerySelectorAll("button").Select(Text));
        Assert.Equal(["Flag"], under[1].QuerySelectorAll("button").Select(Text));
        Assert.Equal("Flagged", Text(under[2]));
    }

    [Fact]
    public void A_comment_held_or_hidden_says_why_and_one_a_moderator_hid_can_only_be_deleted()
    {
        var cut = OpenOn(By("Ann", "Held", mine: true) with { HiddenReason = "held" }, By("Ann", "Hidden", 2, mine: true) with { HiddenReason = "moderator" });

        var under = cut.FindAll("ul.comments .insight-meta");
        Assert.Equal(CommunityInsightsSection.HiddenLabel("held"), Text(under[0].QuerySelector(".tag")!));
        Assert.Equal(["Edit", "Delete"], under[0].QuerySelectorAll("button").Select(Text));
        Assert.Equal(CommunityInsightsSection.HiddenLabel("moderator"), Text(under[1].QuerySelector(".tag")!));
        Assert.Equal(["Delete"], under[1].QuerySelectorAll("button").Select(Text));
    }

    [Fact]
    public void Nothing_can_be_posted_until_something_is_written()
    {
        var cut = OpenOn();
        Assert.True(Button(cut, "Post").HasAttribute("disabled"));

        Box(cut).Input("   ");
        Assert.True(Button(cut, "Post").HasAttribute("disabled"));

        Box(cut).Input("Loved it");
        Assert.False(Button(cut, "Post").HasAttribute("disabled"));
    }

    [Fact]
    public void Posting_sends_the_comment_empties_the_box_and_lists_it()
    {
        Service.Get(CommentsPath, Page());
        Service.On(HttpMethod.Post, CommentsPath, _ =>
        {
            Service.Get(CommentsPath, Page(By("Ann", "Loved it", mine: true)));
            return Service.Json(By("Ann", "Loved it", mine: true));
        });
        var cut = Open();
        cut.WaitForElement("form");

        Box(cut).Input("Loved it");
        NewComment(cut).Submit();

        cut.WaitForAssertion(() => Assert.Equal(["Loved it"], Texts(cut, ".comment-text")));
        Assert.Equal([$$"""{"showId":"{{Show}}","text":"Loved it","isSpoiler":false,"gifId":null}"""], Service.Sent(HttpMethod.Post, CommentsPath));
        Assert.True(string.IsNullOrEmpty(Box(cut).GetAttribute("value")));
        Assert.True(Button(cut, "Post").HasAttribute("disabled"));
        Assert.All(said, Assert.Null);
    }

    [Fact]
    public void A_comment_marked_as_a_spoiler_is_sent_as_one_and_the_next_starts_unmarked()
    {
        var cut = OpenOn();

        Box(cut).Input("It was the twin");
        NewComment(cut).QuerySelector("input[type=checkbox]")!.Change(true);
        NewComment(cut).Submit();

        cut.WaitForAssertion(() => Assert.Single(Service.Sent(HttpMethod.Post, CommentsPath)));
        Assert.Contains("\"isSpoiler\":true", Service.Sent(HttpMethod.Post, CommentsPath)[0], StringComparison.Ordinal);
        cut.WaitForAssertion(() => Assert.False(NewComment(cut).QuerySelector("input[type=checkbox]")!.HasAttribute("checked")));
    }

    [Fact]
    public void A_comment_posted_by_someone_who_had_not_watched_shows_the_comments_revealed_after()
    {
        Service.Get(CommentsPath, new CommentsPage(HiddenUntilWatched: true, 1, []));
        Service.Get($"{CommentsPath}?{Revealed}", Page());
        var cut = Open(watched: false);
        cut.WaitForElement(".panel");
        Button(cut, "Show anyway").Click();
        cut.WaitForElement("form");

        Box(cut).Input("Haven't seen it yet");
        NewComment(cut).Submit();

        cut.WaitForAssertion(() => Assert.Equal([Kept, Revealed, Revealed], Service.Queries(CommentsPath)));
    }

    [Fact]
    public void An_emoji_button_adds_its_emoji_to_what_is_written()
    {
        var cut = OpenOn();
        var emoji = cut.FindAll("[aria-label='Add an emoji'] button");
        Assert.Equal(12, emoji.Count);
        Assert.Equal("Add 😂", emoji[0].GetAttribute("title"));

        Box(cut).Input("Ha");
        cut.FindAll("[aria-label='Add an emoji'] button")[0].Click();

        Assert.Equal("Ha😂", Box(cut).GetAttribute("value"));
        Assert.False(Button(cut, "Post").HasAttribute("disabled"));
    }

    [Fact]
    public void A_comment_the_service_refuses_tells_the_page_why_and_keeps_what_was_written()
    {
        Service.On(HttpMethod.Post, CommentsPath, _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        var cut = OpenOn();
        Box(cut).Input("Loved it");

        NewComment(cut).Submit();

        cut.WaitForAssertion(() => Assert.Equal("That's a lot of requests at once. Please wait a moment and try again.", said.LastOrDefault()));
        Assert.Equal("Loved it", Box(cut).GetAttribute("value"));

        // Sent again once the service takes it: the page is told there is nothing wrong any more.
        Service.On(HttpMethod.Post, CommentsPath, _ => Service.Json(By("Ann", "Loved it", mine: true)));
        NewComment(cut).Submit();

        cut.WaitForAssertion(() => Assert.True(string.IsNullOrEmpty(Box(cut).GetAttribute("value"))));
        Assert.Null(said[^1]);
        Assert.Equal(2, Service.Sent(HttpMethod.Post, CommentsPath).Count);
    }

    [Fact]
    public void Editing_starts_from_the_comment_as_it_is_and_saves_what_it_was_changed_to()
    {
        Service.On(HttpMethod.Put, PathOf(1), _ =>
        {
            Service.Get(CommentsPath, Page(By("Ann", "It was the twin!", mine: true, spoiler: true)));
            return Service.Json(By("Ann", "It was the twin!", mine: true, spoiler: true));
        });
        var cut = OpenOn(By("Ann", "It was the twin", mine: true));

        Button(cut, "Edit").Click();

        var draft = cut.Find("textarea[aria-label='Edit your comment']");
        Assert.Equal("It was the twin", draft.GetAttribute("value"));
        Assert.False(cut.Find("form.comment-edit input[type=checkbox]").HasAttribute("checked"));
        // The comment gives way to its draft, and there isn't a second Edit beside it.
        Assert.Empty(cut.FindAll(".comment-text"));
        Assert.DoesNotContain("Edit", Texts(cut, "button"));

        draft.Input("It was the twin!");
        cut.Find("form.comment-edit input[type=checkbox]").Change(true);
        cut.Find("form.comment-edit").Submit();

        cut.WaitForAssertion(() => Assert.Equal(["Spoiler It was the twin!"], Texts(cut, ".comment-text")));
        Assert.Equal(["""{"text":"It was the twin!","isSpoiler":true}"""], Service.Sent(HttpMethod.Put, PathOf(1)));
        Assert.Empty(cut.FindAll("form.comment-edit"));
    }

    [Fact]
    public void Cancelling_an_edit_leaves_the_comment_as_it_was_and_sends_nothing()
    {
        var cut = OpenOn(By("Ann", "It was the twin", mine: true));
        Button(cut, "Edit").Click();
        cut.Find("textarea[aria-label='Edit your comment']").Input("Never mind");

        Button(cut, "Cancel").Click();

        Assert.Equal(["It was the twin"], Texts(cut, ".comment-text"));
        Assert.Empty(Service.Sent(HttpMethod.Put, PathOf(1)));

        // And the draft thrown away isn't what the next edit starts from.
        Button(cut, "Edit").Click();
        Assert.Equal("It was the twin", cut.Find("textarea[aria-label='Edit your comment']").GetAttribute("value"));
    }

    [Fact]
    public void An_edit_the_service_fails_tells_the_page_and_keeps_the_draft_open()
    {
        Service.Fails(HttpMethod.Put, PathOf(1));
        var cut = OpenOn(By("Ann", "It was the twin", mine: true));
        Button(cut, "Edit").Click();
        cut.Find("textarea[aria-label='Edit your comment']").Input("It was the twin!");

        cut.Find("form.comment-edit").Submit();

        cut.WaitForAssertion(() => Assert.Equal("Something went wrong on our side. Please try again.", said.LastOrDefault()));
        Assert.Equal("It was the twin!", cut.Find("textarea[aria-label='Edit your comment']").GetAttribute("value"));
    }

    [Fact]
    public void Deleting_takes_the_comment_off_the_list()
    {
        Service.On(HttpMethod.Delete, PathOf(1), _ =>
        {
            Service.Get(CommentsPath, Page(By("Sam", "His", 2)));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        var cut = OpenOn(By("Ann", "Mine", mine: true), By("Sam", "His", 2));

        Button(cut, "Delete").Click();

        cut.WaitForAssertion(() => Assert.Equal(["His"], Texts(cut, ".comment-text")));
        Assert.Contains($"DELETE {PathOf(1)}", Service.Calls);
    }

    [Fact]
    public void A_delete_the_service_fails_tells_the_page_and_leaves_the_comment()
    {
        Service.Fails(HttpMethod.Delete, PathOf(1));
        var cut = OpenOn(By("Ann", "Mine", mine: true));

        Button(cut, "Delete").Click();

        cut.WaitForAssertion(() => Assert.Equal("Something went wrong on our side. Please try again.", said.LastOrDefault()));
        Assert.Equal(["Mine"], Texts(cut, ".comment-text"));
    }

    [Fact]
    public void Comments_that_can_not_be_read_say_so_where_they_would_be_and_can_be_asked_for_again()
    {
        Service.Fails(HttpMethod.Get, CommentsPath);

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal("The comments couldn't be read just now. Try again", Text(cut.Find("p.muted"))));
        // Not a failure of the page they are on: it isn't told of one.
        Assert.All(said, Assert.Null);

        Service.Get(CommentsPath, Page(By("Sam", "What an ending")));
        Button(cut, "Try again").Click();

        cut.WaitForAssertion(() => Assert.Equal(["What an ending"], Texts(cut, ".comment-text")));
        Assert.Empty(cut.FindAll("p.muted"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public void A_session_that_ended_or_a_service_that_is_down_is_comments_that_can_not_be_read(HttpStatusCode status)
    {
        Service.Fails(HttpMethod.Get, CommentsPath, status);

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal("The comments couldn't be read just now. Try again", Text(cut.Find("p.muted"))));
    }

    [Fact]
    public void Without_a_connection_the_comments_say_they_can_not_be_read()
    {
        Service.Unreachable = true;

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal("The comments couldn't be read just now. Try again", Text(cut.Find("p.muted"))));
    }

    [Fact]
    public void Where_GIFs_are_off_there_is_no_button_for_one()
    {
        var cut = OpenOn(By("Sam", "What an ending"));

        Assert.DoesNotContain("GIF", Texts(cut, "button"));
    }

    [Fact]
    public void The_GIF_button_opens_and_closes_the_picker_and_says_which_it_is()
    {
        var giphy = JSInterop.SetupModule(GifModule);
        giphy.Setup<List<GifPicture>>("search", _ => true).SetResult([Popcorn]);
        Service.Get(CommentsPath, Page() with { Gifs = Gifs });
        var cut = Open();
        cut.WaitForElement("form");
        Assert.Equal("false", Button(cut, "GIF").GetAttribute("aria-expanded"));
        Assert.Empty(cut.FindAll(".gif-picker"));

        Button(cut, "GIF").Click();

        Assert.Equal("true", Button(cut, "GIF").GetAttribute("aria-expanded"));
        cut.WaitForElement(".gif-picker .gif-grid");

        Button(cut, "GIF").Click();

        Assert.Equal("false", Button(cut, "GIF").GetAttribute("aria-expanded"));
        Assert.Empty(cut.FindAll(".gif-picker"));
    }

    [Fact]
    public void A_GIF_picked_is_shown_under_the_box_and_posted_with_no_words_needed()
    {
        var giphy = JSInterop.SetupModule(GifModule);
        giphy.Setup<List<GifPicture>>("search", _ => true).SetResult([Popcorn]);
        Service.Get(CommentsPath, Page() with { Gifs = Gifs });
        Service.On(HttpMethod.Post, CommentsPath, _ =>
        {
            Service.Get(CommentsPath, Page(By("Ann", null, mine: true) with { Text = "", GifId = "g1" }) with { Gifs = Gifs });
            return Service.Json(By("Ann", "", mine: true) with { GifId = "g1" });
        });
        var cut = Open();
        cut.WaitForElement("form");
        Button(cut, "GIF").Click();
        cut.WaitForElement(".gif-picker .gif-grid");

        cut.Find(".gif-picker .gif-grid button").Click();

        // Picked: the picker closes, the GIF is under the box, and it can be posted as it is.
        Assert.Empty(cut.FindAll(".gif-picker"));
        Assert.Equal("Popcorn", cut.Find(".comment-gif-picked img").GetAttribute("alt"));
        Assert.False(Button(cut, "Post").HasAttribute("disabled"));

        NewComment(cut).Submit();

        cut.WaitForAssertion(() => Assert.Equal("https://media.giphy.test/g1.gif", cut.Find("ul.comments img.comment-gif").GetAttribute("src")));
        Assert.Equal([$$"""{"showId":"{{Show}}","text":null,"isSpoiler":false,"gifId":"g1"}"""], Service.Sent(HttpMethod.Post, CommentsPath));
        Assert.Empty(cut.FindAll(".comment-gif-picked"));
        // A GIF alone has no line of words above it.
        Assert.Empty(cut.FindAll(".comment-text"));
        // The picture is the one just picked: GIPHY isn't asked for it again.
        Assert.DoesNotContain(giphy.Invocations, i => i.Identifier == "resolve");
    }

    [Fact]
    public void A_GIF_picked_can_be_taken_off_again()
    {
        var giphy = JSInterop.SetupModule(GifModule);
        giphy.Setup<List<GifPicture>>("search", _ => true).SetResult([Popcorn]);
        Service.Get(CommentsPath, Page() with { Gifs = Gifs });
        var cut = Open();
        cut.WaitForElement("form");
        Button(cut, "GIF").Click();
        cut.WaitForElement(".gif-picker .gif-grid");
        cut.Find(".gif-picker .gif-grid button").Click();

        Button(cut, "Remove GIF").Click();

        Assert.Empty(cut.FindAll(".comment-gif-picked"));
        Assert.True(Button(cut, "Post").HasAttribute("disabled"));
    }

    [Fact]
    public void A_comment_with_a_GIF_shows_the_picture_the_browser_got_from_GIPHY_for_it()
    {
        var giphy = JSInterop.SetupModule(GifModule);
        giphy.Setup<List<GifPicture>>("resolve", _ => true).SetResult([Popcorn with { Title = "" }]);
        Service.Get(CommentsPath, Page(By("Sam", "This", 1) with { GifId = "g1" }, By("Thandi", "No picture", 2)) with { Gifs = Gifs });

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal("https://media.giphy.test/g1.gif", cut.Find("ul.comments img.comment-gif").GetAttribute("src")));
        Assert.Equal("GIF", cut.Find("ul.comments img.comment-gif").GetAttribute("alt"));
        Assert.Single(cut.FindAll("ul.comments img"));
        var asked = Assert.Single(giphy.Invocations["resolve"]);
        Assert.Equal("a-key", asked.Arguments[0]);
        Assert.Equal(["g1"], Assert.IsType<string[]>(asked.Arguments[1]));
    }

    [Fact]
    public void A_GIF_that_GIPHY_no_longer_has_leaves_the_comment_with_its_words()
    {
        var giphy = JSInterop.SetupModule(GifModule);
        giphy.Setup<List<GifPicture>>("resolve", _ => true).SetResult([]);
        Service.Get(CommentsPath, Page(By("Sam", "This", 1) with { GifId = "gone" }) with { Gifs = Gifs });

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal(["This"], Texts(cut, ".comment-text")));
        Assert.Empty(cut.FindAll("ul.comments img"));
    }

    [Fact]
    public void A_GIPHY_that_is_not_answering_leaves_the_comments_without_their_pictures()
    {
        var giphy = JSInterop.SetupModule(GifModule);
        giphy.Setup<List<GifPicture>>("resolve", _ => true).SetException(new Microsoft.JSInterop.JSException("Failed to fetch"));
        Service.Get(CommentsPath, Page(By("Sam", "This", 1) with { GifId = "g1" }) with { Gifs = Gifs });

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal(["This"], Texts(cut, ".comment-text")));
        Assert.Empty(cut.FindAll("ul.comments img"));
        Assert.All(said, Assert.Null);
    }
}
