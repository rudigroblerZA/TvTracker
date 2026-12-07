using TvTracker.UI.Models;

namespace TvTracker.UI.Services;

/// <summary>
/// "Shows like this", DNA twins and a member's picks, from Analytics.
/// </summary>
public sealed class RecommendationsClient(IHttpClientFactory f, IAccessTokenProvider t, IOfflineStore o, ConnectionState c, ClientInfo i) : ApiClientBase(f, t, o, c, i)
{
    public Task<List<RecommendedShow>?> GetSimilarAsync(Guid showId, int limit = 10, CancellationToken ct = default) =>
        GetAsync<List<RecommendedShow>>(ApiClients.Analytics, $"api/v1/shows/{showId}/similar?limit={limit}", ct, cacheForOffline: true);

    public Task<List<DnaTwin>?> GetDnaTwinsAsync(Guid showId, int limit = 6, CancellationToken ct = default) =>
        GetAsync<List<DnaTwin>>(ApiClients.Analytics, $"api/v1/shows/{showId}/dna-twins?limit={limit}", ct, cacheForOffline: true);

    public Task<List<RecommendedShow>?> GetForYouAsync(int limit = 20, CancellationToken ct = default) =>
        GetAsync<List<RecommendedShow>>(ApiClients.Analytics, $"api/v1/for-you?limit={limit}", ct, cacheForOffline: true,
            withPending: (saved, waiting) => Task.FromResult(saved is null ? null : saved.Where(r => !Dismissed(waiting).Contains(r.ShowId)).ToList()));

    private const string DismissalsPath = "api/v1/dismissals/";

    /// <summary>
    /// The shows dismissed offline, which the saved recommendations leave out while the dismissals wait to be sent.
    /// </summary>
    private static HashSet<Guid> Dismissed(Waiting waiting) =>
        [.. waiting.Queue.Where(c => ApiClients.For(c.Client) == ApiClients.Analytics && c.Method == "POST" && c.Url.StartsWith(DismissalsPath, StringComparison.Ordinal))
            .Select(c => Guid.TryParse(c.Url[DismissalsPath.Length..], out var id) ? id : Guid.Empty)];

    public Task DismissAsync(Guid showId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Analytics, HttpMethod.Post, $"api/v1/dismissals/{showId}", null, ct, queueIfOffline: true);
}
