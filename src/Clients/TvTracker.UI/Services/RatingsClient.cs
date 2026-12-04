using System.Text.Json;
using System.Text.Json.Serialization;
using TvTracker.UI.Models;

namespace TvTracker.UI.Services;

public sealed class RatingsClient(IHttpClientFactory f, IAccessTokenProvider t, IOfflineStore o, ConnectionState c, ClientInfo i) : ApiClientBase(f, t, o, c, i)
{
    public Task<RatingSummary?> GetShowSummaryAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<RatingSummary>(ApiClients.Ratings, $"api/v1/shows/{showId}/ratings/summary", ct, cacheForOffline: true);

    public Task<MyRating?> GetMyShowRatingAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<MyRating>(ApiClients.Ratings, $"api/v1/shows/{showId}/rating", ct, cacheForOffline: true,
            withPending: (saved, waiting) => Rated(saved, waiting, $"api/v1/shows/{showId}/rating"));

    public Task RateShowAsync(Guid showId, int stars, CancellationToken ct = default) =>
        SendAsync(ApiClients.Ratings, HttpMethod.Put, $"api/v1/shows/{showId}/rating", new { stars }, ct, queueIfOffline: true,
            onSent: () => RatedNowAsync($"api/v1/shows/{showId}/rating", stars));

    public Task<RatingSummary?> GetEpisodeSummaryAsync(Guid episodeId, CancellationToken ct = default) =>
        GetAsync<RatingSummary>(ApiClients.Ratings, $"api/v1/episodes/{episodeId}/ratings/summary", ct, cacheForOffline: true);

    public Task<MyRating?> GetMyEpisodeRatingAsync(Guid episodeId, CancellationToken ct = default) =>
        GetAsync<MyRating>(ApiClients.Ratings, $"api/v1/episodes/{episodeId}/rating", ct, cacheForOffline: true,
            withPending: (saved, waiting) => Rated(saved, waiting, $"api/v1/episodes/{episodeId}/rating"));

    /// <summary>
    /// A saved rating as the last rating still queued for it gives it: stars given offline show as given.
    /// </summary>
    private static Task<MyRating?> Rated(MyRating? saved, Waiting waiting, string url) => Task.FromResult(
        waiting.Queue.LastOrDefault(c => c.Client == ApiClients.Ratings && c.Method == "PUT" && c.Url == url) is { Body: { } body } change
            && JsonSerializer.Deserialize<Stars>(body, JsonOptions) is { } given
            ? new MyRating(given.Value, change.CreatedAtUtc.UtcDateTime)
            : saved);

    private sealed record Stars([property: JsonPropertyName("stars")] int Value);

    /// <summary>
    /// The user's episode duels for a show: the next pair and their ranking so far.
    /// </summary>
    public Task<DuelState?> GetDuelsAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<DuelState>(ApiClients.Ratings, $"api/v1/shows/{showId}/duels", ct);

    /// <summary>
    /// Records which of two watched episodes was better; returns the new state.
    /// </summary>
    public Task<DuelState?> DecideDuelAsync(Guid showId, Guid winnerId, Guid loserId, CancellationToken ct = default) =>
        SendAsync<DuelState>(ApiClients.Ratings, HttpMethod.Post, $"api/v1/shows/{showId}/duels", new { winnerId, loserId }, ct);

    /// <summary>
    /// Forgets every duel for the show.
    /// </summary>
    public Task ResetDuelsAsync(Guid showId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Ratings, HttpMethod.Delete, $"api/v1/shows/{showId}/duels", null, ct);

    public Task RateEpisodeAsync(Guid episodeId, Guid showId, int stars, CancellationToken ct = default) =>
        SendAsync(ApiClients.Ratings, HttpMethod.Put, $"api/v1/episodes/{episodeId}/rating", new { showId, stars }, ct, queueIfOffline: true,
            onSent: () => RatedNowAsync($"api/v1/episodes/{episodeId}/rating", stars));

    /// <summary>
    /// Keeps the stars the service just took as the saved answer for the member's rating, which may have been saved
    /// as "not rated" when the page was opened.
    /// </summary>
    private Task RatedNowAsync(string url, int stars) =>
        ResaveAsync<MyRating>(ApiClients.Ratings, url, _ => new MyRating(stars, DateTimeOffset.UtcNow.UtcDateTime));

    public Task<CommentsPage?> GetCommentsAsync(Guid episodeId, bool reveal, bool includeSpoilers, CancellationToken ct = default) =>
        GetAsync<CommentsPage>(ApiClients.Ratings,
            $"api/v1/episodes/{episodeId}/comments?reveal={reveal.ToString().ToLowerInvariant()}&includeSpoilers={includeSpoilers.ToString().ToLowerInvariant()}", ct);

    public Task<Comment?> PostCommentAsync(Guid episodeId, Guid showId, string? text, bool isSpoiler, string? gifId = null, CancellationToken ct = default) =>
        SendAsync<Comment>(ApiClients.Ratings, HttpMethod.Post, $"api/v1/episodes/{episodeId}/comments", new { showId, text, isSpoiler, gifId }, ct);

    public Task<Comment?> EditCommentAsync(Guid commentId, string? text, bool isSpoiler, CancellationToken ct = default) =>
        SendAsync<Comment>(ApiClients.Ratings, HttpMethod.Put, $"api/v1/comments/{commentId}", new { text, isSpoiler }, ct);

    public Task DeleteCommentAsync(Guid commentId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Ratings, HttpMethod.Delete, $"api/v1/comments/{commentId}", null, ct);

    /// <summary>
    /// Flags a comment ("comment") or community insight ("insight"); null when it's gone.
    /// </summary>
    public Task<FlagResult?> FlagAsync(string kind, Guid id, string reason, string? note, CancellationToken ct = default) =>
        SendAsync<FlagResult>(ApiClients.Ratings, HttpMethod.Post,
            kind == "comment" ? $"api/v1/comments/{id}/flag" : $"api/v1/community-insights/{id}/flag", new { Reason = reason, Note = note }, ct);

    /// <summary>
    /// A show's community insights, or one episode's.
    /// </summary>
    public Task<CommunityInsights?> GetCommunityInsightsAsync(Guid showId, Guid? episodeId, CancellationToken ct = default) =>
        GetAsync<CommunityInsights>(ApiClients.Ratings,
            $"api/v1/shows/{showId}/community-insights{(episodeId is { } e ? $"?episodeId={e}" : "")}", ct);

    public Task<CommunityInsight?> PostCommunityInsightAsync(Guid showId, Guid? episodeId, string text, bool isSpoiler, CancellationToken ct = default) =>
        SendAsync<CommunityInsight>(ApiClients.Ratings, HttpMethod.Post, $"api/v1/shows/{showId}/community-insights",
            new { EpisodeId = episodeId, Text = text, IsSpoiler = isSpoiler }, ct);

    public Task DeleteCommunityInsightAsync(Guid id, CancellationToken ct = default) =>
        SendAsync(ApiClients.Ratings, HttpMethod.Delete, $"api/v1/community-insights/{id}", null, ct);

    public Task SetHelpfulAsync(Guid id, bool helpful, CancellationToken ct = default) =>
        SendAsync(ApiClients.Ratings, helpful ? HttpMethod.Put : HttpMethod.Delete, $"api/v1/community-insights/{id}/helpful", null, ct);

    public Task<Correction?> SuggestCorrectionAsync(Guid showId, Guid? episodeId, string field, string? currentValue, string suggestedValue,
        string? note, string? context, CancellationToken ct = default) =>
        SendAsync<Correction>(ApiClients.Ratings, HttpMethod.Post, "api/v1/corrections",
            new { ShowId = showId, EpisodeId = episodeId, Field = field, CurrentValue = currentValue, SuggestedValue = suggestedValue, Note = note, Context = context }, ct);

    public Task<List<Correction>?> GetMyCorrectionsAsync(CancellationToken ct = default) =>
        GetAsync<List<Correction>>(ApiClients.Ratings, "api/v1/me/corrections", ct);

    /// <summary>
    /// The moderation queue, for moderators; null for anyone else.
    /// </summary>
    public Task<ModerationQueue?> GetModerationQueueAsync(CancellationToken ct = default) =>
        GetAsync<ModerationQueue>(ApiClients.Ratings, "api/v1/moderation", ct);

    /// <summary>
    /// Restores (shows again) or removes a flagged or held post.
    /// </summary>
    public Task SettlePostAsync(string kind, Guid id, bool restore, CancellationToken ct = default) =>
        SendAsync(ApiClients.Ratings, HttpMethod.Post, $"api/v1/moderation/posts/{kind}/{id}/{(restore ? "restore" : "remove")}", null, ct);

    /// <summary>
    /// Accepts (applying <paramref name="value"/>, or the suggestion), rejects or reverts a correction.
    /// </summary>
    public Task<Correction?> ReviewCorrectionAsync(Guid id, string action, string? value = null, CancellationToken ct = default) =>
        SendAsync<Correction>(ApiClients.Ratings, HttpMethod.Post, $"api/v1/moderation/corrections/{id}/{action}",
            action == "accept" ? new { Value = value } : null, ct);

    public Task<Reactions?> GetReactionsAsync(Guid episodeId, CancellationToken ct = default) =>
        GetAsync<Reactions>(ApiClients.Ratings, $"api/v1/episodes/{episodeId}/reactions", ct, cacheForOffline: true,
            withPending: (saved, waiting) => Task.FromResult(Reacted(saved, waiting, $"api/v1/episodes/{episodeId}/reaction")));

    /// <summary>
    /// The saved reactions with the member's last queued one in place of theirs: the counts move with it, so the
    /// emoji they chose offline shows as chosen and counted.
    /// </summary>
    private static Reactions? Reacted(Reactions? saved, Waiting waiting, string url)
    {
        if (waiting.Queue.LastOrDefault(c => c.Client == ApiClients.Ratings && c.Url == url && c.Method is "PUT" or "DELETE") is not { } change)
        {
            return saved;
        }
        return With(saved, change.Method == "PUT" && change.Body is { } body ? JsonSerializer.Deserialize<Chosen>(body, JsonOptions)?.Emoji : null);
    }

    /// <summary>
    /// The reactions with the member's own changed to <paramref name="mine"/> (null for none), counts with it.
    /// </summary>
    private static Reactions? With(Reactions? saved, string? mine)
    {
        var was = saved?.Mine;
        if (mine == was)
        {
            return saved;
        }
        var counts = (saved?.Counts ?? []).Select(c => c.Emoji == was ? c with { Count = c.Count - 1 } : c).Where(c => c.Count > 0).ToList();
        if (mine is not null)
        {
            var at = counts.FindIndex(c => c.Emoji == mine);
            if (at < 0)
            {
                counts.Add(new ReactionCount(mine, 1));
            }
            else
            {
                counts[at] = counts[at] with { Count = counts[at].Count + 1 };
            }
        }
        return new Reactions(counts, mine);
    }

    private sealed record Chosen(string? Emoji);

    public Task ReactAsync(Guid episodeId, string emoji, CancellationToken ct = default) =>
        SendAsync(ApiClients.Ratings, HttpMethod.Put, $"api/v1/episodes/{episodeId}/reaction", new { emoji }, ct, queueIfOffline: true,
            onSent: () => ResaveAsync<Reactions>(ApiClients.Ratings, $"api/v1/episodes/{episodeId}/reactions", saved => With(saved, emoji)));

    public Task RemoveReactionAsync(Guid episodeId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Ratings, HttpMethod.Delete, $"api/v1/episodes/{episodeId}/reaction", null, ct, queueIfOffline: true,
            onSent: () => ResaveAsync<Reactions>(ApiClients.Ratings, $"api/v1/episodes/{episodeId}/reactions", saved => With(saved, null)));

    public Task<EpisodeCharacterVotes?> GetCharacterVotesAsync(Guid episodeId, CancellationToken ct = default) =>
        GetAsync<EpisodeCharacterVotes>(ApiClients.Ratings, $"api/v1/episodes/{episodeId}/character-votes", ct);

    public Task<ShowCharacterVotes?> GetShowCharacterVotesAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<ShowCharacterVotes>(ApiClients.Ratings, $"api/v1/shows/{showId}/character-votes", ct);

    /// <summary>
    /// Votes, and returns the episode's votes as they then stand.
    /// </summary>
    public Task<EpisodeCharacterVotes?> VoteCharacterAsync(Guid episodeId, Guid personId, CancellationToken ct = default) =>
        SendAsync<EpisodeCharacterVotes>(ApiClients.Ratings, HttpMethod.Put, $"api/v1/episodes/{episodeId}/character-vote", new { personId }, ct);

    public Task<EpisodeCharacterVotes?> RemoveCharacterVoteAsync(Guid episodeId, CancellationToken ct = default) =>
        SendAsync<EpisodeCharacterVotes>(ApiClients.Ratings, HttpMethod.Delete, $"api/v1/episodes/{episodeId}/character-vote", null, ct);
}
