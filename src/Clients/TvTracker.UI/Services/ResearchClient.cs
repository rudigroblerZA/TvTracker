using TvTracker.UI.Models;

namespace TvTracker.UI.Services;

public sealed class ResearchClient(IHttpClientFactory f, IAccessTokenProvider t, IOfflineStore o, ConnectionState c, ClientInfo i) : ApiClientBase(f, t, o, c, i)
{
    /// <summary>
    /// What the show has won; null when nothing is known.
    /// </summary>
    public Task<AwardedShow?> GetAwardsAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<AwardedShow>(ApiClients.Research, $"api/v1/shows/{showId}/awards", ct, cacheForOffline: true);

    /// <summary>
    /// The most-awarded popular shows, most wins first.
    /// </summary>
    public Task<List<AwardedShow>?> GetMostAwardedAsync(int limit = 60, CancellationToken ct = default) =>
        GetAsync<List<AwardedShow>>(ApiClients.Research, $"api/v1/awards?limit={limit}", ct, cacheForOffline: true);

    /// <summary>
    /// The show's saved research, its trusted record; null when none is saved. Public.
    /// </summary>
    public Task<SavedResearch?> GetSavedAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<SavedResearch>(ApiClients.Research, $"api/v1/shows/{showId}/research", ct, cacheForOffline: true);

    /// <summary>
    /// The research workspace; null unless the user is a moderator.
    /// </summary>
    public Task<ResearchWorkspace?> GetWorkspaceAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<ResearchWorkspace>(ApiClients.Research, $"api/v1/research/{showId}", ct);

    /// <summary>
    /// Shows with research, most recently worked on first; null unless the user is a moderator.
    /// </summary>
    public Task<List<ResearchedShow>?> GetResearchedAsync(CancellationToken ct = default) =>
        GetAsync<List<ResearchedShow>>(ApiClients.Research, "api/v1/research", ct);

    /// <summary>
    /// What to research next; null unless the user is a moderator.
    /// </summary>
    public Task<ResearchQueue?> GetQueueAsync(CancellationToken ct = default) =>
        GetAsync<ResearchQueue>(ApiClients.Research, "api/v1/research/queue", ct);

    /// <summary>
    /// Starts the research assistant's run now.
    /// </summary>
    public Task RunAssistantAsync(CancellationToken ct = default) =>
        SendAsync(ApiClients.Research, HttpMethod.Post, "api/v1/research/assistant/run", null, ct);

    public Task<ResearchWorkspace?> GatherAsync(Guid showId, CancellationToken ct = default) =>
        SendAsync<ResearchWorkspace>(ApiClients.Research, HttpMethod.Post, $"api/v1/research/{showId}/gather", null, ct);

    public Task<ResearchWorkspace?> AddSourceAsync(Guid showId, string url, CancellationToken ct = default) =>
        SendAsync<ResearchWorkspace>(ApiClients.Research, HttpMethod.Post, $"api/v1/research/{showId}/sources", new { Url = url }, ct);

    public Task IncludeSourceAsync(Guid showId, Guid sourceId, bool included, CancellationToken ct = default) =>
        SendAsync(ApiClients.Research, HttpMethod.Put, $"api/v1/research/{showId}/sources/{sourceId}", new { Included = included }, ct);

    public Task RemoveSourceAsync(Guid showId, Guid sourceId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Research, HttpMethod.Delete, $"api/v1/research/{showId}/sources/{sourceId}", null, ct);

    /// <summary>
    /// Starts a draft in the background; the workspace says when it's ready.
    /// </summary>
    public Task StartDraftAsync(Guid showId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Research, HttpMethod.Post, $"api/v1/research/{showId}/draft", null, ct);

    public Task KeepDraftAsync(Guid showId, string? text, CancellationToken ct = default) =>
        SendAsync(ApiClients.Research, HttpMethod.Put, $"api/v1/research/{showId}/draft", new { Text = text }, ct);

    /// <summary>
    /// The show's episode notes; null unless the user is a moderator.
    /// </summary>
    public Task<List<EpisodeNote>?> GetEpisodeNotesAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<List<EpisodeNote>>(ApiClients.Research, $"api/v1/research/{showId}/episode-notes", ct);

    public Task<EpisodeNote?> SetEpisodeNoteAsync(Guid showId, Guid episodeId, string mark, string reason, string sourceUrl, CancellationToken ct = default) =>
        SendAsync<EpisodeNote>(ApiClients.Research, HttpMethod.Put, $"api/v1/research/{showId}/episode-notes/{episodeId}",
            new { Mark = mark, Reason = reason, SourceUrl = sourceUrl }, ct);

    public Task RemoveEpisodeNoteAsync(Guid showId, Guid episodeId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Research, HttpMethod.Delete, $"api/v1/research/{showId}/episode-notes/{episodeId}", null, ct);

    public Task<ResearchSaveResult?> SaveAsync(Guid showId, string insight, IReadOnlyList<ResearchFactChoice> facts, CancellationToken ct = default) =>
        SendAsync<ResearchSaveResult>(ApiClients.Research, HttpMethod.Post, $"api/v1/research/{showId}/save", new { Insight = insight, Facts = facts }, ct);
}
