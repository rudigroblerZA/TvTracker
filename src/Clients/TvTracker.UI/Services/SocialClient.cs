using TvTracker.UI.Models;

namespace TvTracker.UI.Services;

public sealed class SocialClient(IHttpClientFactory f, IAccessTokenProvider t, IOfflineStore o, ConnectionState c, ClientInfo i) : ApiClientBase(f, t, o, c, i)
{
    public Task<MySocial?> GetMeAsync(CancellationToken ct = default) =>
        GetAsync<MySocial>(ApiClients.Social, "api/v1/me/social", ct);

    public Task<SocialSettings?> UpdateSettingsAsync(SocialSettings settings, CancellationToken ct = default) =>
        SendAsync<SocialSettings>(ApiClients.Social, HttpMethod.Put, "api/v1/me/social/settings", settings, ct);

    /// <summary>
    /// The newest activity of the people the user follows; pass the last page's NextBefore for older items.
    /// </summary>
    public Task<Feed?> GetFeedAsync(DateTime? before = null, CancellationToken ct = default) =>
        GetAsync<Feed>(ApiClients.Social, before is { } b ? $"api/v1/feed?before={Uri.EscapeDataString(b.ToString("O"))}" : "api/v1/feed", ct);

    public Task<List<SocialPerson>?> SearchAsync(string query, CancellationToken ct = default) =>
        GetAsync<List<SocialPerson>>(ApiClients.Social, $"api/v1/people?q={Uri.EscapeDataString(query)}", ct);

    public Task<SocialPersonPage?> GetPersonAsync(string userId, CancellationToken ct = default) =>
        GetAsync<SocialPersonPage>(ApiClients.Social, $"api/v1/people/{Uri.EscapeDataString(userId)}", ct);

    public Task<List<SocialPerson>?> GetFollowersAsync(string userId, CancellationToken ct = default) =>
        GetAsync<List<SocialPerson>>(ApiClients.Social, $"api/v1/people/{Uri.EscapeDataString(userId)}/followers", ct);

    public Task<List<SocialPerson>?> GetFollowingAsync(string userId, CancellationToken ct = default) =>
        GetAsync<List<SocialPerson>>(ApiClients.Social, $"api/v1/people/{Uri.EscapeDataString(userId)}/following", ct);

    /// <summary>
    /// Following a private profile makes a request: the result says which.
    /// </summary>
    public Task<FollowState?> FollowAsync(string userId, CancellationToken ct = default) =>
        SendAsync<FollowState>(ApiClients.Social, HttpMethod.Post, $"api/v1/people/{Uri.EscapeDataString(userId)}/follow", null, ct);

    public Task<List<SocialPerson>?> GetFollowRequestsAsync(CancellationToken ct = default) =>
        GetAsync<List<SocialPerson>>(ApiClients.Social, "api/v1/me/follow-requests", ct);

    public Task ApproveRequestAsync(string userId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Social, HttpMethod.Post, $"api/v1/me/follow-requests/{Uri.EscapeDataString(userId)}/approve", null, ct);

    public Task DeclineRequestAsync(string userId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Social, HttpMethod.Delete, $"api/v1/me/follow-requests/{Uri.EscapeDataString(userId)}", null, ct);

    public Task<List<SocialPerson>?> GetBlocksAsync(CancellationToken ct = default) =>
        GetAsync<List<SocialPerson>>(ApiClients.Social, "api/v1/me/blocks", ct);

    public Task BlockAsync(string userId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Social, HttpMethod.Post, $"api/v1/people/{Uri.EscapeDataString(userId)}/block", null, ct);

    public Task UnblockAsync(string userId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Social, HttpMethod.Delete, $"api/v1/people/{Uri.EscapeDataString(userId)}/block", null, ct);

    public Task<SharedList?> GetSharedListAsync(string userId, Guid listId, CancellationToken ct = default) =>
        GetAsync<SharedList>(ApiClients.Social, $"api/v1/people/{Uri.EscapeDataString(userId)}/lists/{listId}", ct);

    /// <summary>
    /// The people the user follows (and can see) who follow, watch or rated this show.
    /// </summary>
    public Task<FriendsOnShow?> GetFriendsOnShowAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<FriendsOnShow>(ApiClients.Social, $"api/v1/shows/{showId}/friends", ct);

    /// <summary>
    /// Shows the user and someone else both follow or have started; null when the user can't see their activity.
    /// </summary>
    public Task<Together?> GetTogetherAsync(string userId, CancellationToken ct = default) =>
        GetAsync<Together>(ApiClients.Social, $"api/v1/people/{Uri.EscapeDataString(userId)}/together", ct);

    /// <summary>
    /// The queue for an evening with someone else; null when the user can't see their activity.
    /// </summary>
    public Task<TonightTogether?> GetTonightTogetherAsync(string userId, int perShow = 8, CancellationToken ct = default) =>
        GetAsync<TonightTogether>(ApiClients.Social, $"api/v1/people/{Uri.EscapeDataString(userId)}/tonight?perShow={perShow}", ct);

    public Task UnfollowAsync(string userId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Social, HttpMethod.Delete, $"api/v1/people/{Uri.EscapeDataString(userId)}/follow", null, ct);

    public Task<List<GroupSummary>?> GetGroupsAsync(CancellationToken ct = default) =>
        GetAsync<List<GroupSummary>>(ApiClients.Social, "api/v1/groups", ct);

    public Task<WatchGroup?> GetGroupAsync(Guid groupId, CancellationToken ct = default) =>
        GetAsync<WatchGroup>(ApiClients.Social, $"api/v1/groups/{groupId}", ct);

    public Task<WatchGroup?> CreateGroupAsync(string name, CancellationToken ct = default) =>
        SendAsync<WatchGroup>(ApiClients.Social, HttpMethod.Post, "api/v1/groups", new { name }, ct);

    /// <summary>
    /// Puts a friend (someone the member follows and who follows them) in the group; null when they aren't one.
    /// </summary>
    public Task<WatchGroup?> AddGroupMemberAsync(Guid groupId, string userId, CancellationToken ct = default) =>
        SendAsync<WatchGroup>(ApiClients.Social, HttpMethod.Post, $"api/v1/groups/{groupId}/members", new { userId }, ct);

    public Task LeaveGroupAsync(Guid groupId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Social, HttpMethod.Delete, $"api/v1/groups/{groupId}/members/me", null, ct);

    /// <summary>
    /// A link one person can accept within a week: they and the member then follow each other, and with a group,
    /// they join it.
    /// </summary>
    public Task<GroupInvite?> CreateInviteAsync(Guid? groupId = null, CancellationToken ct = default) =>
        SendAsync<GroupInvite>(ApiClients.Social, HttpMethod.Post, "api/v1/invites", new { groupId }, ct);

    /// <summary>
    /// Who an invite is from; null for one that has run out, been used or never was.
    /// </summary>
    public Task<InvitePreview?> GetInviteAsync(string code, CancellationToken ct = default) =>
        GetAsync<InvitePreview>(ApiClients.Social, $"api/v1/invites/{Uri.EscapeDataString(code)}", ct);

    public Task<AcceptedInvite?> AcceptInviteAsync(string code, CancellationToken ct = default) =>
        SendAsync<AcceptedInvite>(ApiClients.Social, HttpMethod.Post, $"api/v1/invites/{Uri.EscapeDataString(code)}/accept", null, ct);

    /// <param name="closesInDays">How long the round stays open, counted by the service from when it opens it; null for
    /// no closing time.</param>
    public Task<PickRound?> OpenRoundAsync(Guid groupId, int? closesInDays = null, CancellationToken ct = default) =>
        SendAsync<PickRound>(ApiClients.Social, HttpMethod.Post, $"api/v1/groups/{groupId}/rounds", new { closesInDays }, ct);

    public Task<PickRound?> GetRoundAsync(Guid roundId, CancellationToken ct = default) =>
        GetAsync<PickRound>(ApiClients.Social, $"api/v1/rounds/{roundId}", ct);

    public Task<PickRound?> SuggestAsync(Guid roundId, Guid showId, CancellationToken ct = default) =>
        SendAsync<PickRound>(ApiClients.Social, HttpMethod.Post, $"api/v1/rounds/{roundId}/suggestions", new { showId }, ct);

    /// <param name="value">"yes", "maybe" or "no".</param>
    public Task<PickRound?> VoteAsync(Guid roundId, Guid showId, string value, CancellationToken ct = default) =>
        SendAsync<PickRound>(ApiClients.Social, HttpMethod.Put, $"api/v1/rounds/{roundId}/votes", new { showId, value }, ct);

    public Task<List<LeagueSummary>?> GetLeaguesAsync(Guid groupId, CancellationToken ct = default) =>
        GetAsync<List<LeagueSummary>>(ApiClients.Social, $"api/v1/groups/{groupId}/leagues", ct);

    /// <summary>
    /// The episodes a league can be opened on (finales soon, of shows the group follows) and the question templates.
    /// </summary>
    public Task<LeagueOffers?> GetLeagueOffersAsync(Guid groupId, CancellationToken ct = default) =>
        GetAsync<LeagueOffers>(ApiClients.Social, $"api/v1/groups/{groupId}/league-offers", ct);

    public Task<League?> OpenLeagueAsync(Guid groupId, Guid episodeId, IEnumerable<QuestionDraft> questions, CancellationToken ct = default) =>
        SendAsync<League>(ApiClients.Social, HttpMethod.Post, $"api/v1/groups/{groupId}/leagues", new { episodeId, questions = questions.Select(q => q.ToRequest()) }, ct);

    /// <param name="spoilers">Asks for how the episode went although the member hasn't watched it.</param>
    public Task<League?> GetLeagueAsync(Guid leagueId, bool spoilers = false, CancellationToken ct = default) =>
        GetAsync<League>(ApiClients.Social, $"api/v1/leagues/{leagueId}{(spoilers ? "?spoilers=true" : "")}", ct);

    /// <summary>
    /// The member plays the league from now on, and gets its questions.
    /// </summary>
    public Task<League?> JoinLeagueAsync(Guid leagueId, CancellationToken ct = default) =>
        SendAsync<League>(ApiClients.Social, HttpMethod.Post, $"api/v1/leagues/{leagueId}/players", new { }, ct);

    /// <summary>
    /// Keeps the member's answers; a blank one takes theirs back. Refused once the episode has aired.
    /// </summary>
    public Task<League?> PredictAsync(Guid leagueId, IEnumerable<KeyValuePair<Guid, string?>> answers, CancellationToken ct = default) =>
        SendAsync<League>(ApiClients.Social, HttpMethod.Put, $"api/v1/leagues/{leagueId}/predictions",
            new { answers = answers.Select(a => new { questionId = a.Key, value = a.Value }) }, ct);

    /// <summary>
    /// The member, who has watched the episode, says what a question's answer was.
    /// </summary>
    public Task<League?> SayAnswerAsync(Guid questionId, string value, CancellationToken ct = default) =>
        SendAsync<League>(ApiClients.Social, HttpMethod.Put, $"api/v1/questions/{questionId}/answer-vote", new { value }, ct);

    /// <summary>
    /// Replaces the league's questions; refused once the episode has aired.
    /// </summary>
    public Task<League?> SetLeagueQuestionsAsync(Guid leagueId, IEnumerable<QuestionDraft> questions, CancellationToken ct = default) =>
        SendAsync<League>(ApiClients.Social, HttpMethod.Put, $"api/v1/leagues/{leagueId}/questions", new { questions = questions.Select(q => q.ToRequest()) }, ct);

    /// <summary>
    /// Says the member has nothing to suggest this round, so it doesn't wait for them.
    /// </summary>
    public Task<PickRound?> PassAsync(Guid roundId, CancellationToken ct = default) =>
        SendAsync<PickRound>(ApiClients.Social, HttpMethod.Post, $"api/v1/rounds/{roundId}/pass", null, ct);

    public Task<PickRound?> CloseRoundAsync(Guid roundId, CancellationToken ct = default) =>
        SendAsync<PickRound>(ApiClients.Social, HttpMethod.Post, $"api/v1/rounds/{roundId}/close", null, ct);
}
