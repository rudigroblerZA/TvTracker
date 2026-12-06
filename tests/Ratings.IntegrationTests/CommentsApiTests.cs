using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Ratings.API.Apis;
using Ratings.API.Services;
using Ratings.Data;

namespace Ratings.IntegrationTests;

/// <summary>
/// Episode comments, reactions and readers' flags over HTTP: what a post may say, who sees it, and what its author
/// alone may do with it.
/// </summary>
public sealed class CommentsApiTests(RatingsApp app) : IClassFixture<RatingsApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string userId = NewUser();
    private readonly Guid show = Guid.NewGuid();
    private readonly Guid episode = Guid.NewGuid();

    private static string NewUser() => $"user-{Guid.NewGuid():N}";

    private HttpClient Me => app.ClientFor(userId, "Ada Lovelace");

    private string Comments => $"/api/v1/episodes/{episode}/comments";

    private async Task<CommentDto> PostAsync(HttpClient client, string text, bool spoiler = false)
    {
        using var response = await client.PostAsJsonAsync(Comments, new PostCommentRequest(show, text, spoiler), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await RatingsApp.ReadAsync<CommentDto>(response);
    }

    [Fact]
    public async Task A_visitor_cannot_read_post_or_react()
    {
        using var read = await app.Visitor.GetAsync(Comments, Ct);
        using var posted = await app.Visitor.PostAsJsonAsync(Comments, new PostCommentRequest(show, "Hello", false), Ct);
        using var reacted = await app.Visitor.PutAsJsonAsync($"/api/v1/episodes/{episode}/reaction", new ReactRequest("🔥"), Ct);
        using var flagged = await app.Visitor.PostAsJsonAsync($"/api/v1/comments/{Guid.NewGuid()}/flag", new FlagRequest("spam", null), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, read.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, posted.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, reacted.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, flagged.StatusCode);
    }

    [Fact]
    public async Task A_posted_comment_carries_the_members_name_and_is_theirs()
    {
        using var response = await Me.PostAsJsonAsync(Comments, new PostCommentRequest(show, "  What an ending.  ", false), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var comment = await RatingsApp.ReadAsync<CommentDto>(response);
        Assert.Equal($"/api/v1/comments/{comment.Id}", response.Headers.Location?.OriginalString);
        Assert.Equal(("Ada Lovelace", "What an ending.", true, false), (comment.DisplayName, comment.Text, comment.IsMine, comment.IsSpoiler));
        Assert.Null(comment.HiddenReason);
        await using var db = app.Context();
        var kept = await db.Comments.SingleAsync(c => c.Id == comment.Id, Ct);
        Assert.Equal((userId, show, episode), (kept.UserId, kept.ShowId, kept.EpisodeId));
    }

    [Fact]
    public async Task A_member_without_a_name_posts_as_Viewer()
    {
        using var nameless = app.ClientFor(NewUser());

        var comment = await PostAsync(nameless, "Who was that?");

        Assert.Equal("Viewer", comment.DisplayName);
    }

    [Fact]
    public async Task A_comment_that_is_empty_too_long_or_uses_a_blocked_word_is_refused()
    {
        using var empty = await Me.PostAsJsonAsync(Comments, new PostCommentRequest(show, "   ", false), Ct);
        using var tooLong = await Me.PostAsJsonAsync(Comments, new PostCommentRequest(show, new string('a', Comment.MaxLength + 1), false), Ct);
        using var blocked = await Me.PostAsJsonAsync(Comments, new PostCommentRequest(show, $"That was {RatingsApp.BlockedTerm.ToUpperInvariant()}!", false), Ct);

        await RatingsApp.AssertRefusedAsync(empty, "text", "Write up to 2000 characters, or pick a GIF.");
        await RatingsApp.AssertRefusedAsync(tooLong, "text");
        await RatingsApp.AssertRefusedAsync(blocked, "text", "That contains words that aren't allowed here.");
        await using var db = app.Context();
        Assert.False(await db.Comments.AnyAsync(c => c.UserId == userId, Ct));
    }

    [Fact]
    public async Task A_gif_is_refused_while_gifs_are_off()
    {
        using var response = await Me.PostAsJsonAsync(Comments, new PostCommentRequest(show, "Look", false, "3o7abKhOpu0NwenH3O"), Ct);

        await RatingsApp.AssertRefusedAsync(response, "gifId", "That GIF can't be posted.");
    }

    [Fact]
    public async Task Comments_stay_hidden_until_the_episode_is_watched_or_the_reader_asks()
    {
        using var author = app.ClientFor(NewUser(), "Grace");
        await PostAsync(author, "The twist!");

        var unwatched = await RatingsApp.GetAsync<CommentsDto>(Me, Comments);
        var revealed = await RatingsApp.GetAsync<CommentsDto>(Me, $"{Comments}?reveal=true");
        await app.WatchedAsync(userId, show, episode);
        var watched = await RatingsApp.GetAsync<CommentsDto>(Me, Comments);

        Assert.True(unwatched.HiddenUntilWatched);
        Assert.Equal(1, unwatched.TotalCount);
        Assert.Empty(unwatched.Comments);
        Assert.False(revealed.HiddenUntilWatched);
        Assert.Equal("The twist!", Assert.Single(revealed.Comments).Text);
        var comment = Assert.Single(watched.Comments);
        Assert.Equal(("Grace", "The twist!", false), (comment.DisplayName, comment.Text, comment.IsMine));
        Assert.Null(watched.Gifs);
    }

    [Fact]
    public async Task Another_members_spoiler_is_blanked_until_asked_for_and_ones_own_never_is()
    {
        using var author = app.ClientFor(NewUser());
        await PostAsync(author, "He was dead all along", spoiler: true);
        await PostAsync(Me, "I guessed the ending", spoiler: true);

        var plain = await RatingsApp.GetAsync<CommentsDto>(Me, $"{Comments}?reveal=true");
        var withSpoilers = await RatingsApp.GetAsync<CommentsDto>(Me, $"{Comments}?reveal=true&includeSpoilers=true");

        var theirs = Assert.Single(plain.Comments, c => !c.IsMine);
        Assert.True(theirs.IsSpoiler);
        Assert.Null(theirs.Text);
        Assert.Equal("I guessed the ending", Assert.Single(plain.Comments, c => c.IsMine).Text);
        Assert.Equal("He was dead all along", Assert.Single(withSpoilers.Comments, c => !c.IsMine).Text);
    }

    [Fact]
    public async Task A_comment_with_a_link_is_held_and_only_its_author_sees_it()
    {
        var held = await PostAsync(Me, "Read more at https://example.com/recap");
        using var reader = app.ClientFor(NewUser());

        var mine = await RatingsApp.GetAsync<CommentsDto>(Me, $"{Comments}?reveal=true");
        var theirs = await RatingsApp.GetAsync<CommentsDto>(reader, $"{Comments}?reveal=true");

        Assert.Equal(HiddenReasons.Held, held.HiddenReason);
        Assert.Equal(HiddenReasons.Held, Assert.Single(mine.Comments).HiddenReason);
        Assert.Equal(0, theirs.TotalCount);
        Assert.Empty(theirs.Comments);
    }

    [Fact]
    public async Task Comments_come_newest_first_a_page_at_a_time()
    {
        await using (var db = app.Context())
        {
            var start = app.Time.GetUtcNow().UtcDateTime.AddDays(-2);
            db.Comments.AddRange(Enumerable.Range(1, 3).Select(i => new Comment
            {
                Id = Guid.NewGuid(),
                EpisodeId = episode,
                ShowId = show,
                UserId = NewUser(),
                DisplayName = "Someone",
                Text = $"Comment {i}",
                CreatedAtUtc = start.AddMinutes(i)
            }));
            await db.SaveChangesAsync(Ct);
        }

        var first = await RatingsApp.GetAsync<CommentsDto>(Me, $"{Comments}?reveal=true&pageSize=2");
        var second = await RatingsApp.GetAsync<CommentsDto>(Me, $"{Comments}?reveal=true&pageSize=2&page=2");

        Assert.Equal(3, first.TotalCount);
        Assert.Equal(["Comment 3", "Comment 2"], first.Comments.Select(c => c.Text));
        Assert.Equal(["Comment 1"], second.Comments.Select(c => c.Text));
    }

    [Fact]
    public async Task An_author_edits_their_comment_but_not_twice_in_a_few_seconds()
    {
        var comment = await PostAsync(Me, "First thougts");

        using var edited = await Me.PutAsJsonAsync($"/api/v1/comments/{comment.Id}", new EditCommentRequest("First thoughts", true), Ct);
        using var tooSoon = await Me.PutAsJsonAsync($"/api/v1/comments/{comment.Id}", new EditCommentRequest("Second thoughts", true), Ct);
        app.Time.Advance(Moderation.EditEvery);
        using var later = await Me.PutAsJsonAsync($"/api/v1/comments/{comment.Id}", new EditCommentRequest("Second thoughts", false), Ct);

        var first = await RatingsApp.ReadAsync<CommentDto>(edited);
        Assert.Equal(("First thoughts", true), (first.Text, first.IsSpoiler));
        Assert.NotNull(first.EditedAtUtc);
        Assert.Equal(HttpStatusCode.TooManyRequests, tooSoon.StatusCode);
        var second = await RatingsApp.ReadAsync<CommentDto>(later);
        Assert.Equal(("Second thoughts", false), (second.Text, second.IsSpoiler));
        await using var db = app.Context();
        Assert.Equal("Second thoughts", (await db.Comments.SingleAsync(c => c.Id == comment.Id, Ct)).Text);
    }

    [Fact]
    public async Task Another_members_comment_cannot_be_edited_or_deleted()
    {
        var comment = await PostAsync(Me, "Mine to keep");
        using var another = app.ClientFor(NewUser());

        using var edited = await another.PutAsJsonAsync($"/api/v1/comments/{comment.Id}", new EditCommentRequest("Defaced", false), Ct);
        using var deleted = await another.DeleteAsync($"/api/v1/comments/{comment.Id}", Ct);

        Assert.Equal(HttpStatusCode.NotFound, edited.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, deleted.StatusCode);
        await using var db = app.Context();
        Assert.Equal("Mine to keep", (await db.Comments.SingleAsync(c => c.Id == comment.Id, Ct)).Text);
    }

    [Fact]
    public async Task Deleting_ones_comment_takes_its_flags_with_it()
    {
        var comment = await PostAsync(Me, "Regrettable");
        using var reader = app.ClientFor(NewUser());
        using var flagged = await reader.PostAsJsonAsync($"/api/v1/comments/{comment.Id}/flag", new FlagRequest("off-topic", null), Ct);

        using var deleted = await Me.DeleteAsync($"/api/v1/comments/{comment.Id}", Ct);
        using var again = await Me.DeleteAsync($"/api/v1/comments/{comment.Id}", Ct);

        Assert.Equal(HttpStatusCode.OK, flagged.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        await using var db = app.Context();
        Assert.False(await db.Comments.AnyAsync(c => c.Id == comment.Id, Ct));
        Assert.False(await db.Flags.AnyAsync(f => f.TargetId == comment.Id, Ct));
    }

    [Fact]
    public async Task The_post_after_twenty_in_an_hour_is_refused_until_the_hour_passes()
    {
        var now = app.Time.GetUtcNow().UtcDateTime;
        await using (var db = app.Context())
        {
            db.Comments.AddRange(Enumerable.Range(0, Moderation.PostsPerHour).Select(i => new Comment
            {
                Id = Guid.NewGuid(),
                EpisodeId = Guid.NewGuid(),
                ShowId = show,
                UserId = userId,
                DisplayName = "Ada Lovelace",
                Text = $"Post {i}",
                CreatedAtUtc = now.AddMinutes(-i)
            }));
            await db.SaveChangesAsync(Ct);
        }

        using var refused = await Me.PostAsJsonAsync(Comments, new PostCommentRequest(show, "One more", false), Ct);
        using var insight = await Me.PostAsJsonAsync($"/api/v1/shows/{show}/community-insights", new PostInsightRequest(null, "One more thing about this show", false), Ct);
        app.Time.Advance(TimeSpan.FromMinutes(45));
        using var allowed = await Me.PostAsJsonAsync(Comments, new PostCommentRequest(show, "One more", false), Ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Contains("That's a lot of posts in an hour.", await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.TooManyRequests, insight.StatusCode);
        Assert.Equal(HttpStatusCode.Created, allowed.StatusCode);
    }

    [Fact]
    public async Task A_reaction_is_one_per_member_and_changing_it_moves_the_count()
    {
        var url = $"/api/v1/episodes/{episode}/reaction";
        using var another = app.ClientFor(NewUser());
        using var theirs = await another.PutAsJsonAsync(url, new ReactRequest("🔥"), Ct);
        using var first = await Me.PutAsJsonAsync(url, new ReactRequest("🔥"), Ct);
        var agreed = await RatingsApp.GetAsync<ReactionsDto>(Me, $"/api/v1/episodes/{episode}/reactions");

        using var changed = await Me.PutAsJsonAsync(url, new ReactRequest("😢"), Ct);
        var split = await RatingsApp.GetAsync<ReactionsDto>(Me, $"/api/v1/episodes/{episode}/reactions");
        using var removed = await Me.DeleteAsync(url, Ct);
        var left = await RatingsApp.GetAsync<ReactionsDto>(Me, $"/api/v1/episodes/{episode}/reactions");

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal([new ReactionCountDto("🔥", 2)], agreed.Counts);
        Assert.Equal("🔥", agreed.Mine);
        Assert.Equal("😢", split.Mine);
        Assert.Equal([new ReactionCountDto("🔥", 1), new ReactionCountDto("😢", 1)], split.Counts.OrderBy(c => c.Emoji, StringComparer.Ordinal));
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal([new ReactionCountDto("🔥", 1)], left.Counts);
        Assert.Null(left.Mine);
    }

    [Fact]
    public async Task A_reaction_outside_the_allowed_set_is_refused()
    {
        using var response = await Me.PutAsJsonAsync($"/api/v1/episodes/{episode}/reaction", new ReactRequest("💩"), Ct);

        await RatingsApp.AssertRefusedAsync(response, "emoji");
        await using var db = app.Context();
        Assert.False(await db.Reactions.AnyAsync(r => r.UserId == userId, Ct));
    }

    [Fact]
    public async Task A_flag_needs_a_known_reason_a_post_that_exists_and_someone_elses_post()
    {
        var mine = await PostAsync(Me, "My own words");
        using var reader = app.ClientFor(NewUser());

        using var badReason = await reader.PostAsJsonAsync($"/api/v1/comments/{mine.Id}/flag", new FlagRequest("boring", null), Ct);
        using var missing = await reader.PostAsJsonAsync($"/api/v1/comments/{Guid.NewGuid()}/flag", new FlagRequest("spam", null), Ct);
        using var own = await Me.PostAsJsonAsync($"/api/v1/comments/{mine.Id}/flag", new FlagRequest("spam", null), Ct);

        await RatingsApp.AssertRefusedAsync(badReason, "reason");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        await RatingsApp.AssertRefusedAsync(own, "id", "You can't flag your own post.");
        await using var db = app.Context();
        Assert.False(await db.Flags.AnyAsync(f => f.TargetId == mine.Id, Ct));
    }

    [Fact]
    public async Task Two_spoiler_flags_mark_a_comment_a_spoiler_and_a_third_flag_hides_it()
    {
        var comment = await PostAsync(Me, "She did it");
        var url = $"/api/v1/comments/{comment.Id}/flag";
        using var first = app.ClientFor(NewUser());
        using var second = app.ClientFor(NewUser());
        using var third = app.ClientFor(NewUser());

        var one = await RatingsApp.ReadAsync<FlagResultDto>(await first.PostAsJsonAsync(url, new FlagRequest("spoiler", "  gives it away  "), Ct));
        var oneAgain = await RatingsApp.ReadAsync<FlagResultDto>(await first.PostAsJsonAsync(url, new FlagRequest("spoiler", null), Ct));
        var two = await RatingsApp.ReadAsync<FlagResultDto>(await second.PostAsJsonAsync(url, new FlagRequest("spoiler", null), Ct));
        var three = await RatingsApp.ReadAsync<FlagResultDto>(await third.PostAsJsonAsync(url, new FlagRequest("abuse", null), Ct));

        Assert.Equal(new FlagResultDto(false, false), one);
        Assert.Equal(new FlagResultDto(false, false), oneAgain);
        Assert.Equal(new FlagResultDto(false, true), two);
        Assert.Equal(new FlagResultDto(true, false), three);
        await using var db = app.Context();
        var kept = await db.Comments.SingleAsync(c => c.Id == comment.Id, Ct);
        Assert.Equal((true, HiddenReasons.Flags), (kept.IsSpoiler, kept.HiddenReason));
        Assert.Equal(3, await db.Flags.CountAsync(f => f.TargetId == comment.Id, Ct));
        Assert.Equal("gives it away", (await db.Flags.SingleAsync(f => f.TargetId == comment.Id && f.Note != null, Ct)).Note);
        var readers = await RatingsApp.GetAsync<CommentsDto>(third, $"{Comments}?reveal=true");
        Assert.Empty(readers.Comments);
        var authors = await RatingsApp.GetAsync<CommentsDto>(Me, $"{Comments}?reveal=true");
        Assert.Equal(HiddenReasons.Flags, Assert.Single(authors.Comments).HiddenReason);
    }
}
