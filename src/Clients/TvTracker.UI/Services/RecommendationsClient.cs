using TvTracker.UI.Models;

namespace TvTracker.UI.Services;

public sealed class RecommendationsClient(IHttpClientFactory f, IAccessTokenProvider t, IOfflineStore o, ConnectionState c, ClientInfo i) : ApiClientBase(f, t, o, c, i)
{
    public Task<List<RecommendedShow>?> GetSimilarAsync(Guid showId, int limit = 10, CancellationToken ct = default) =>
        GetAsync<List<RecommendedShow>>(ApiClients.Recommendations, $"api/v1/shows/{showId}/similar?limit={limit}", ct, cacheForOffline: true);

    public Task<List<DnaTwin>?> GetDnaTwinsAsync(Guid showId, int limit = 6, CancellationToken ct = default) =>
        GetAsync<List<DnaTwin>>(ApiClients.Recommendations, $"api/v1/shows/{showId}/dna-twins?limit={limit}", ct, cacheForOffline: true);

    public Task<List<RecommendedShow>?> GetForYouAsync(int limit = 20, CancellationToken ct = default) =>
        GetAsync<List<RecommendedShow>>(ApiClients.Recommendations, $"api/v1/for-you?limit={limit}", ct, cacheForOffline: true);

    public Task DismissAsync(Guid showId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Recommendations, HttpMethod.Post, $"api/v1/dismissals/{showId}", null, ct, queueIfOffline: true);
}
