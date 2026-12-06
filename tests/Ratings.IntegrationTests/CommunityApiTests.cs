using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Ratings.API.Apis;
using Ratings.Data;

namespace Ratings.IntegrationTests;

/// <summary>
/// The community's other contributions over HTTP: insights and their helpful votes, suggested corrections and what a
/// moderator does with them and with flagged posts, episode duels, and favourite-character votes.
/// </summary>
public sealed class CommunityApiTests(RatingsApp app) : IClassFixture<RatingsApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string userId = NewUser();
    private readonly Guid show = Guid.NewGuid();
    private readonly Guid episode = Guid.NewGuid();

    private static string NewUser() => $"user-{Guid.NewGuid():N}";

    private HttpClient Me => app.ClientFor(userId, "Ada Lovelace");

    private string Insights => $"/api/v1/shows/{show}/community-insights";

    private async Task<CommunityInsightDto> PostInsightAsync(HttpClient client, string text)
    {
        using var response = await client.PostAsJsonAsync(Insights, new PostInsightRequest(null, text, false), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await RatingsApp.ReadAsync<CommunityInsightDto>(response);
    }

    private async Task<CorrectionDto> SuggestAsync(HttpClient client, string field, string value, Guid? episodeId = null, Guid? showId = null)
    {
        using var response = await client.PostAsJsonAsync("/api/v1/corrections",
            new SuggestCorrectionRequest(showId ?? show, episodeId, field, "As it is", value, "Checked the credits", "The Show"), Ct);
        return await RatingsApp.ReadAsync<CorrectionDto>(response);
    }

    [Fact]
    public async Task A_visitor_reaches_none_of_it()
    {
        using var insights = await app.Visitor.GetAsync(Insights, Ct);
        using var corrections = await app.Visitor.GetAsync("/api/v1/me/corrections", Ct);
        using var queue = await app.Visitor.GetAsync("/api/v1/moderation", Ct);
        using var duels = await app.Visitor.GetAsync($"/api/v1/shows/{show}/duels", Ct);
        using var vote = await app.Visitor.PutAsJsonAsync($"/api/v1/episodes/{episode}/character-vote", new CharacterVoteRequest(Guid.NewGuid()), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, insights.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, corrections.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, queue.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, duels.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, vote.StatusCode);
    }

    [Fact]
    public async Task An_insight_is_ten_to_a_thousand_characters()
    {
        using var tooShort = await Me.PostAsJsonAsync(Insights, new PostInsightRequest(null, "Too short", false), Ct);
        using var tooLong = await Me.PostAsJsonAsync(Insights, new PostInsightRequest(null, new string('a', 1001), false), Ct);

        await RatingsApp.AssertRefusedAsync(tooShort, "text", "An insight is 10 to 1000 characters.");
        await RatingsApp.AssertRefusedAsync(tooLong, "text");
        Assert.Equal(0, (await RatingsApp.GetAsync<CommunityInsightsDto>(Me, Insights)).Total);
    }

    [Fact]
    public async Task Insights_come_most_helpful_first_and_say_what_the_reader_did()
    {
        using var author = app.ClientFor(NewUser(), "Grace");
        var plain = await PostInsightAsync(author, "The pilot was shot two years earlier.");
        var helpful = await PostInsightAsync(author, "Season two improves a great deal.");
        var mine = await PostInsightAsync(Me, "Skip the clip show in season three.");

        using var voted = await Me.PutAsync($"/api/v1/community-insights/{helpful.Id}/helpful", null, Ct);
        using var votedAgain = await Me.PutAsync($"/api/v1/community-insights/{helpful.Id}/helpful", null, Ct);
        using var ownVote = await Me.PutAsync($"/api/v1/community-insights/{mine.Id}/helpful", null, Ct);
        var listed = await RatingsApp.GetAsync<CommunityInsightsDto>(Me, Insights);
        using var unvoted = await Me.DeleteAsync($"/api/v1/community-insights/{helpful.Id}/helpful", Ct);
        var after = await RatingsApp.GetAsync<CommunityInsightsDto>(Me, Insights);

        Assert.Equal(HttpStatusCode.NoContent, voted.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, votedAgain.StatusCode);
        await RatingsApp.AssertRefusedAsync(ownVote, "id", "You can't mark your own insight helpful.");
        Assert.Equal(3, listed.Total);
        var top = listed.Insights[0];
        Assert.Equal((helpful.Id, "Grace", 1, true, false), (top.Id, top.DisplayName, top.Helpful, top.VotedHelpful, top.IsMine));
        Assert.True(Assert.Single(listed.Insights, i => i.Id == mine.Id).IsMine);
        Assert.Equal(0, Assert.Single(listed.Insights, i => i.Id == plain.Id).Helpful);
        Assert.Equal(HttpStatusCode.NoContent, unvoted.StatusCode);
        Assert.All(after.Insights, i => Assert.Equal((0, false), (i.Helpful, i.VotedHelpful)));
    }

    [Fact]
    public async Task An_insight_is_its_authors_alone_to_delete_and_its_votes_go_with_it()
    {
        var insight = await PostInsightAsync(Me, "The theme tune changes every season.");
        using var another = app.ClientFor(NewUser());
        using var voted = await another.PutAsync($"/api/v1/community-insights/{insight.Id}/helpful", null, Ct);

        using var byAnother = await another.DeleteAsync($"/api/v1/community-insights/{insight.Id}", Ct);
        using var byAuthor = await Me.DeleteAsync($"/api/v1/community-insights/{insight.Id}", Ct);

        Assert.Equal(HttpStatusCode.NotFound, byAnother.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, byAuthor.StatusCode);
        await using var db = app.Context();
        Assert.False(await db.Insights.AnyAsync(i => i.Id == insight.Id, Ct));
        Assert.False(await db.InsightVotes.AnyAsync(v => v.InsightId == insight.Id, Ct));
    }

    [Fact]
    public async Task A_correction_must_name_a_known_field_with_a_value_that_fits_it()
    {
        async Task<HttpResponseMessage> TryAsync(string field, string value, Guid? episodeId) =>
            await Me.PostAsJsonAsync("/api/v1/corrections", new SuggestCorrectionRequest(show, episodeId, field, null, value, null, null), Ct);

        using var unknownField = await TryAsync("show-poster", "x", null);
        using var episodeFieldOnShow = await TryAsync("episode-title", "The One", null);
        using var badDate = await TryAsync("episode-airdate", "15/06/2026", episode);
        using var badRuntime = await TryAsync("episode-runtime", "601", episode);

        await RatingsApp.AssertRefusedAsync(unknownField, "suggestedValue");
        await RatingsApp.AssertRefusedAsync(episodeFieldOnShow, "suggestedValue", "That field belongs to an episode.");
        await RatingsApp.AssertRefusedAsync(badDate, "suggestedValue", "An air date is yyyy-MM-dd.");
        await RatingsApp.AssertRefusedAsync(badRuntime, "suggestedValue", "A runtime is 1 to 600 minutes.");
        Assert.Empty(await RatingsApp.GetAsync<List<CorrectionDto>>(Me, "/api/v1/me/corrections"));
    }

    [Fact]
    public async Task Suggesting_again_for_the_same_field_rewrites_the_pending_suggestion()
    {
        var first = await SuggestAsync(Me, "episode-title", "The Begining", episode);
        var second = await SuggestAsync(Me, "episode-title", "The Beginning", episode);
        using var another = app.ClientFor(NewUser());
        await SuggestAsync(another, "episode-runtime", "42", episode);

        var mine = await RatingsApp.GetAsync<List<CorrectionDto>>(Me, "/api/v1/me/corrections");

        Assert.Equal(first.Id, second.Id);
        var correction = Assert.Single(mine);
        Assert.Equal(("episode-title", "The Beginning", "pending", "Ada Lovelace"),
            (correction.Field, correction.SuggestedValue, correction.Status, correction.DisplayName));
        Assert.Equal(("As it is", "Checked the credits", "The Show"), (correction.CurrentValue, correction.Note, correction.Context));
    }

    [Fact]
    public async Task The_moderation_queue_and_its_actions_are_not_there_for_other_members()
    {
        var correction = await SuggestAsync(Me, "show-summary", "A better summary of the show.");
        var insight = await PostInsightAsync(Me, "An insight that should stay put.");

        using var queue = await Me.GetAsync("/api/v1/moderation", Ct);
        using var accepted = await Me.PostAsync($"/api/v1/moderation/corrections/{correction.Id}/accept", null, Ct);
        using var rejected = await Me.PostAsync($"/api/v1/moderation/corrections/{correction.Id}/reject", null, Ct);
        using var removed = await Me.PostAsync($"/api/v1/moderation/posts/insight/{insight.Id}/remove", null, Ct);

        Assert.Equal(HttpStatusCode.NotFound, queue.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, accepted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, rejected.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
        await using var db = app.Context();
        Assert.Equal("pending", (await db.Corrections.SingleAsync(c => c.Id == correction.Id, Ct)).Status);
        Assert.Null((await db.Insights.SingleAsync(i => i.Id == insight.Id, Ct)).HiddenReason);
    }

    [Fact]
    public async Task A_moderator_sees_a_flagged_post_and_removing_it_settles_its_flags_and_stops_its_author_editing()
    {
        using var posted = await Me.PostAsJsonAsync($"/api/v1/episodes/{episode}/comments", new PostCommentRequest(show, "Buy my course", false), Ct);
        var comment = await RatingsApp.ReadAsync<CommentDto>(posted);
        using var reader = app.ClientFor(NewUser());
        using var flagged = await reader.PostAsJsonAsync($"/api/v1/comments/{comment.Id}/flag", new FlagRequest("spam", "an advert"), Ct);
        var moderatorId = NewUser();
        using var moderator = app.Moderator(moderatorId);

        var queue = await RatingsApp.GetAsync<ModerationQueueDto>(moderator, "/api/v1/moderation");
        using var removed = await moderator.PostAsync($"/api/v1/moderation/posts/comment/{comment.Id}/remove", null, Ct);
        using var unknownKind = await moderator.PostAsync($"/api/v1/moderation/posts/review/{comment.Id}/remove", null, Ct);
        var after = await RatingsApp.GetAsync<ModerationQueueDto>(moderator, "/api/v1/moderation");
        using var edited = await Me.PutAsJsonAsync($"/api/v1/comments/{comment.Id}", new EditCommentRequest("Something else", false), Ct);
        using var flaggedAgain = await reader.PostAsJsonAsync($"/api/v1/comments/{comment.Id}/flag", new FlagRequest("spam", null), Ct);

        var waiting = Assert.Single(queue.Posts, p => p.Id == comment.Id);
        Assert.Equal(("comment", "Ada Lovelace", "Buy my course"), (waiting.Kind, waiting.Author, waiting.Text));
        Assert.Equal(("spam", "an advert"), (Assert.Single(waiting.Flags).Reason, waiting.Flags[0].Note));
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknownKind.StatusCode);
        Assert.DoesNotContain(after.Posts, p => p.Id == comment.Id);
        var logged = Assert.Single(after.Log, a => a.TargetId == comment.Id);
        Assert.Equal(("Mo Derator", "remove", "comment", "Buy my course"), (logged.Moderator, logged.Action, logged.TargetKind, logged.Summary));
        Assert.Equal(HttpStatusCode.Conflict, edited.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, flaggedAgain.StatusCode);
        await using var db = app.Context();
        Assert.Equal(HiddenReasons.Moderator, (await db.Comments.SingleAsync(c => c.Id == comment.Id, Ct)).HiddenReason);
        Assert.True((await db.Flags.SingleAsync(f => f.TargetId == comment.Id, Ct)).Resolved);
        Assert.Equal(moderatorId, (await db.ModerationActions.SingleAsync(a => a.TargetId == comment.Id, Ct)).ModeratorId);
    }

    [Fact]
    public async Task Accepting_a_correction_sends_the_moderators_value_to_the_catalog_and_reverting_takes_it_back()
    {
        var correction = await SuggestAsync(Me, "episode-title", "The Begining", episode);
        using var moderator = app.Moderator(NewUser());

        using var accepted = await moderator.PostAsJsonAsync($"/api/v1/moderation/corrections/{correction.Id}/accept", new AcceptCorrectionRequest(" The Beginning "), Ct);
        using var acceptedTwice = await moderator.PostAsync($"/api/v1/moderation/corrections/{correction.Id}/accept", null, Ct);
        using var reverted = await moderator.PostAsync($"/api/v1/moderation/corrections/{correction.Id}/revert", null, Ct);

        var result = await RatingsApp.ReadAsync<CorrectionDto>(accepted);
        Assert.Equal(("accepted", "The Beginning", "Mo Derator"), (result.Status, result.SuggestedValue, result.ReviewedBy));
        Assert.Equal(HttpStatusCode.NotFound, acceptedTwice.StatusCode);
        Assert.Equal("reverted", (await RatingsApp.ReadAsync<CorrectionDto>(reverted)).Status);
        var applied = Assert.Single(app.SyncRequests, r => r.Method == HttpMethod.Post && r.Body.Contains(correction.Id.ToString(), StringComparison.Ordinal));
        Assert.Equal("/api/v1/overrides", applied.Path);
        var sent = System.Text.Json.JsonDocument.Parse(applied.Body).RootElement;
        Assert.Equal((show, episode, "episode-title", "The Beginning"),
            (sent.GetProperty("showId").GetGuid(), sent.GetProperty("episodeId").GetGuid(), sent.GetProperty("field").GetString(), sent.GetProperty("value").GetString()));
        Assert.Contains(app.SyncRequests, r => r.Method == HttpMethod.Delete && r.Path == $"/api/v1/overrides/{correction.Id}");
        Assert.Equal("reverted", Assert.Single(await RatingsApp.GetAsync<List<CorrectionDto>>(Me, "/api/v1/me/corrections")).Status);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.BadRequest, HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError, HttpStatusCode.ServiceUnavailable)]
    public async Task A_correction_the_catalog_does_not_take_stays_pending(HttpStatusCode fromCatalog, HttpStatusCode answered)
    {
        var refusedShow = Guid.NewGuid();
        app.SyncAnswers[refusedShow] = fromCatalog;
        var correction = await SuggestAsync(Me, "show-summary", "A summary the catalog won't take.", showId: refusedShow);
        using var moderator = app.Moderator(NewUser());

        using var accepted = await moderator.PostAsync($"/api/v1/moderation/corrections/{correction.Id}/accept", null, Ct);

        Assert.Equal(answered, accepted.StatusCode);
        await using var db = app.Context();
        Assert.Equal("pending", (await db.Corrections.SingleAsync(c => c.Id == correction.Id, Ct)).Status);
        Assert.False(await db.ModerationActions.AnyAsync(a => a.TargetId == correction.Id, Ct));
    }

    [Fact]
    public async Task A_rejected_correction_is_marked_so_without_asking_the_catalog()
    {
        var correction = await SuggestAsync(Me, "other", "The poster is of a different show.");
        using var moderator = app.Moderator(NewUser());

        using var rejected = await moderator.PostAsync($"/api/v1/moderation/corrections/{correction.Id}/reject", null, Ct);
        using var reverted = await moderator.PostAsync($"/api/v1/moderation/corrections/{correction.Id}/revert", null, Ct);

        var result = await RatingsApp.ReadAsync<CorrectionDto>(rejected);
        Assert.Equal("rejected", result.Status);
        Assert.Equal(app.Time.GetUtcNow().UtcDateTime, result.ReviewedAtUtc);
        Assert.Equal(HttpStatusCode.NotFound, reverted.StatusCode);
        Assert.DoesNotContain(app.SyncRequests, r => r.Body.Contains(correction.Id.ToString(), StringComparison.Ordinal) || r.Path.EndsWith(correction.Id.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_duel_is_between_two_watched_episodes_of_the_show()
    {
        var (first, second, unwatched) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await app.WatchedAsync(userId, show, first, second);
        var url = $"/api/v1/shows/{show}/duels";

        using var withUnwatched = await Me.PostAsJsonAsync(url, new DuelRequest(first, unwatched), Ct);
        using var withItself = await Me.PostAsJsonAsync(url, new DuelRequest(first, first), Ct);
        using var onAnotherShow = await Me.PostAsJsonAsync($"/api/v1/shows/{Guid.NewGuid()}/duels", new DuelRequest(first, second), Ct);

        await RatingsApp.AssertRefusedAsync(withUnwatched, "episodes", "Pick between two different episodes of this show that you've watched.");
        await RatingsApp.AssertRefusedAsync(withItself, "episodes");
        await RatingsApp.AssertRefusedAsync(onAnotherShow, "episodes");
        var state = await RatingsApp.GetAsync<DuelStateDto>(Me, url);
        Assert.Equal((2, 0), (state.Watched, state.Duels));
        Assert.Empty(state.Ranking);
        Assert.Equal(new[] { first, second }.Order(), new[] { state.Pair!.First, state.Pair.Second }.Order());
    }

    [Fact]
    public async Task A_decided_duel_ranks_the_winner_first_for_that_member_alone_until_they_start_over()
    {
        var (winner, loser) = (Guid.NewGuid(), Guid.NewGuid());
        await app.WatchedAsync(userId, show, winner, loser);
        var anotherId = NewUser();
        await app.WatchedAsync(anotherId, show, winner, loser);
        using var another = app.ClientFor(anotherId);
        var url = $"/api/v1/shows/{show}/duels";

        using var decided = await Me.PostAsJsonAsync(url, new DuelRequest(winner, loser), Ct);
        var theirs = await RatingsApp.GetAsync<DuelStateDto>(another, url);
        using var theirReset = await another.DeleteAsync(url, Ct);
        var kept = await RatingsApp.GetAsync<DuelStateDto>(Me, url);
        using var reset = await Me.DeleteAsync(url, Ct);
        var cleared = await RatingsApp.GetAsync<DuelStateDto>(Me, url);

        var state = await RatingsApp.ReadAsync<DuelStateDto>(decided);
        Assert.Equal(1, state.Duels);
        Assert.Equal([(winner, 1, 0), (loser, 0, 1)], state.Ranking.Select(r => (r.EpisodeId, r.Wins, r.Losses)));
        Assert.True(state.Ranking[0].Score > state.Ranking[1].Score);
        Assert.Equal(0, theirs.Duels);
        Assert.Equal(1, kept.Duels);
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        Assert.Equal((2, 0), (cleared.Watched, cleared.Duels));
    }

    [Fact]
    public async Task A_character_vote_needs_the_episode_watched_and_someone_from_the_cast()
    {
        var (lead, guest, stranger) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        app.Casts[show] = [lead, guest];
        var url = $"/api/v1/episodes/{episode}/character-vote";

        using var unwatched = await Me.PutAsJsonAsync(url, new CharacterVoteRequest(lead), Ct);
        var locked = await RatingsApp.GetAsync<EpisodeCharacterVotesDto>(Me, $"/api/v1/episodes/{episode}/character-votes");
        await app.WatchedAsync(userId, show, episode);
        using var nobody = await Me.PutAsJsonAsync(url, new CharacterVoteRequest(Guid.Empty), Ct);
        using var outsider = await Me.PutAsJsonAsync(url, new CharacterVoteRequest(stranger), Ct);

        Assert.Equal(HttpStatusCode.Conflict, unwatched.StatusCode);
        Assert.True(locked.Locked);
        await RatingsApp.AssertRefusedAsync(nobody, "personId", "Say which cast member.");
        await RatingsApp.AssertRefusedAsync(outsider, "personId", "Pick someone from the show's cast.");
        await using var db = app.Context();
        Assert.False(await db.CharacterVotes.AnyAsync(v => v.EpisodeId == episode, Ct));
    }

    [Fact]
    public async Task Character_votes_are_counted_for_the_episode_and_the_shows_favourites_are_open_to_visitors()
    {
        var (lead, guest) = (Guid.NewGuid(), Guid.NewGuid());
        app.Casts[show] = [lead, guest];
        var anotherId = NewUser();
        await app.WatchedAsync(userId, show, episode);
        await app.WatchedAsync(anotherId, show, episode);
        using var another = app.ClientFor(anotherId);
        var url = $"/api/v1/episodes/{episode}/character-vote";

        using var theirs = await another.PutAsJsonAsync(url, new CharacterVoteRequest(lead), Ct);
        using var first = await Me.PutAsJsonAsync(url, new CharacterVoteRequest(guest), Ct);
        using var changed = await Me.PutAsJsonAsync(url, new CharacterVoteRequest(lead), Ct);
        var ofShow = await RatingsApp.GetAsync<ShowCharacterVotesDto>(app.Visitor, $"/api/v1/shows/{show}/character-votes");
        using var removed = await Me.DeleteAsync(url, Ct);

        var split = await RatingsApp.ReadAsync<EpisodeCharacterVotesDto>(first);
        Assert.Equal((false, 2, (Guid?)guest), (split.Locked, split.Total, split.Mine));
        var agreed = await RatingsApp.ReadAsync<EpisodeCharacterVotesDto>(changed);
        Assert.Equal([new CharacterVoteCountDto(lead, 2)], agreed.Counts);
        Assert.Equal(lead, agreed.Mine);
        Assert.Equal(2, ofShow.Total);
        Assert.Equal([new CharacterVoteCountDto(lead, 2)], ofShow.Top);
        var left = await RatingsApp.ReadAsync<EpisodeCharacterVotesDto>(removed);
        Assert.Equal((1, (Guid?)null), (left.Total, left.Mine));
    }

    [Fact]
    public async Task The_export_holds_what_the_member_posted_voted_and_decided()
    {
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        await app.WatchedAsync(userId, show, first, second);
        await PostInsightAsync(Me, "Worth it for the finale alone.");
        await SuggestAsync(Me, "show-summary", "A summary with the right year in it.");
        using var decided = await Me.PostAsJsonAsync($"/api/v1/shows/{show}/duels", new DuelRequest(first, second), Ct);
        using var reacted = await Me.PutAsJsonAsync($"/api/v1/episodes/{first}/reaction", new ReactRequest("👏"), Ct);
        using var another = app.ClientFor(NewUser());
        var theirs = await PostInsightAsync(another, "An insight from somebody else entirely.");
        using var voted = await Me.PutAsync($"/api/v1/community-insights/{theirs.Id}/helpful", null, Ct);

        var export = await RatingsApp.GetAsync<System.Text.Json.JsonElement>(Me, "/api/v1/me/export");

        Assert.Equal("Worth it for the finale alone.", Assert.Single(export.GetProperty("communityInsights").EnumerateArray()).GetProperty("text").GetString());
        Assert.Equal("A summary with the right year in it.", Assert.Single(export.GetProperty("corrections").EnumerateArray()).GetProperty("suggestedValue").GetString());
        Assert.Equal(first, Assert.Single(export.GetProperty("episodeDuels").EnumerateArray()).GetProperty("winnerId").GetGuid());
        Assert.Equal("👏", Assert.Single(export.GetProperty("reactions").EnumerateArray()).GetProperty("emoji").GetString());
        Assert.Equal(theirs.Id, Assert.Single(export.GetProperty("helpfulVotes").EnumerateArray()).GetProperty("insightId").GetGuid());
        Assert.DoesNotContain("An insight from somebody else entirely.", export.GetRawText());
    }
}
