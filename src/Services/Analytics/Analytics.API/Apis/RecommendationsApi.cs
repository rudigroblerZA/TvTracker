using System.Security.Claims;
using Analytics.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using TvTracker;

namespace Analytics.API.Apis;

public record RecommendedShowDto(Guid ShowId, string Title, string? PosterUrl, double Score, string Reason);

/// <param name="Similarity">How alike the two DNAs are, 0-1.</param>
/// <param name="SharedTraits">Distinctive traits both shows have, strongest first ("Drops all at once").</param>
/// <param name="OtherGenres">The twin's genres the show doesn't have: what it's about instead.</param>
public record DnaTwinDto(Guid ShowId, string Title, string? PosterUrl, double Similarity, IReadOnlyList<string> SharedTraits, IReadOnlyList<string> OtherGenres);

/// <summary>
/// Recommendations: "shows like this" and DNA twins on a show's page (open to visitors, like the page), and a member's
/// own picks with the shows they dismissed. The endpoints load and shape; what is picked and why is the engine's
/// (<see cref="SimilarShows"/>, <see cref="DnaTwins"/>, <see cref="ForYou"/>, through <see cref="Recommender"/>).
/// </summary>
public static class RecommendationsApi
{
    private static readonly HybridCacheEntryOptions ShowCache = new() { Expiration = TimeSpan.FromMinutes(30), LocalCacheExpiration = TimeSpan.FromMinutes(30) };

    // Kept in this process only: the key names a member.
    private static readonly HybridCacheEntryOptions JustBuilt = new()
    {
        Expiration = TimeSpan.FromMinutes(2),
        LocalCacheExpiration = TimeSpan.FromMinutes(2),
        Flags = HybridCacheEntryFlags.DisableDistributedCache
    };

    public static IEndpointRouteBuilder MapRecommendationsApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1");

        api.MapGet("/shows/{showId:guid}/similar", GetSimilarAsync);
        api.MapGet("/shows/{showId:guid}/dna-twins", GetDnaTwinsAsync).RequireFeature(FeatureFlags.DnaTwins);

        var mine = api.MapGroup("").RequireAuthorization();
        mine.MapGet("/for-you", GetForYouAsync);
        mine.MapPost("/dismissals/{showId:guid}", DismissAsync);
        mine.MapDelete("/dismissals/{showId:guid}", UndismissAsync);

        return app;
    }

    private static async Task<Ok<List<RecommendedShowDto>>> GetSimilarAsync(
        Guid showId, IServiceScopeFactory scopes, HybridCache cache, int limit = 10, CancellationToken ct = default)
    {
        limit = Math.Clamp(limit, 1, 30);

        var similar = await cache.GetOrCreateAsync(
            $"recs:similar:{showId}:{limit}",
            token => OnItsOwnAsync(scopes, async (recommender, db) => await ToDtosAsync(await recommender.SimilarAsync(showId, limit, token), db, token)),
            ShowCache, cancellationToken: ct);

        return TypedResults.Ok(similar);
    }

    /// <summary>
    /// Shows made like this one but about something else; empty when the show has no DNA yet.
    /// </summary>
    private static async Task<Ok<List<DnaTwinDto>>> GetDnaTwinsAsync(
        Guid showId, IServiceScopeFactory scopes, HybridCache cache, int limit = 6, CancellationToken ct = default)
    {
        limit = Math.Clamp(limit, 1, 20);

        var twins = await cache.GetOrCreateAsync(
            $"recs:dna-twins:{showId}:{limit}",
            token => OnItsOwnAsync(scopes, async (recommender, db) =>
            {
                var found = await recommender.DnaTwinsAsync(showId, limit, token);
                var ids = found.Select(t => t.ShowId).ToList();
                var shows = await db.Shows.AsNoTracking().Where(s => ids.Contains(s.ShowId))
                    .Select(s => new { s.ShowId, s.Title, s.PosterUrl }).ToDictionaryAsync(s => s.ShowId, token);
                return found
                    .Where(t => shows.ContainsKey(t.ShowId))
                    .Select(t => new DnaTwinDto(t.ShowId, shows[t.ShowId].Title, shows[t.ShowId].PosterUrl, t.Similarity, t.SharedTraits, t.OtherGenres))
                    .ToList();
            }),
            ShowCache, cancellationToken: ct);

        return TypedResults.Ok(twins);
    }

    /// <summary>
    /// The member's stored list. One with nothing stored has theirs worked out on the spot, and not again for a few
    /// minutes when that leaves nothing stored either (no show to pick): otherwise every request would work it out.
    /// </summary>
    private static async Task<Ok<List<RecommendedShowDto>>> GetForYouAsync(
        ClaimsPrincipal user, RecommendationStore store, AnalyticsContext db, HybridCache cache, IServiceScopeFactory scopes,
        int limit = 20, CancellationToken ct = default)
    {
        var userId = user.GetUserId();
        var rows = await store.GetAsync(userId, ct);
        if (rows.Count == 0)
        {
            // What is kept is only that it was done; the list is what is stored by then, at the cost of reading it.
            // Requests for the same member at once share one run of this: see OnItsOwnAsync.
            await cache.GetOrCreateAsync(
                $"recs:for-you-built:{userId}",
                async token =>
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<RecommendationStore>().BuildFirstAsync(userId, token);
                    return true;
                },
                JustBuilt, cancellationToken: ct);
            rows = await store.GetAsync(userId, ct);
        }

        var picks = rows
            .Take(Math.Clamp(limit, 1, RecommendationStore.ListSize))
            .Select(r => new ScoredShow(r.ShowId, r.Score, r.Reason))
            .ToList();

        return TypedResults.Ok(await ToDtosAsync(picks, db, ct));
    }

    private static async Task<NoContent> DismissAsync(Guid showId, ClaimsPrincipal user, RecommendationStore store, CancellationToken ct)
    {
        await store.DismissAsync(user.GetUserId(), showId, ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> UndismissAsync(Guid showId, ClaimsPrincipal user, RecommendationStore store, CancellationToken ct)
    {
        await store.UndismissAsync(user.GetUserId(), showId, ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// What a cache entry is made by, with services of its own. Requests for the same entry at once share one run of
    /// it, and the request that started it may be gone, its services with it, before the others have their answer.
    /// </summary>
    private static async ValueTask<T> OnItsOwnAsync<T>(IServiceScopeFactory scopes, Func<Recommender, AnalyticsContext, Task<T>> make)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await make(scope.ServiceProvider.GetRequiredService<Recommender>(), scope.ServiceProvider.GetRequiredService<AnalyticsContext>());
    }

    private static async Task<List<RecommendedShowDto>> ToDtosAsync(List<ScoredShow> picks, AnalyticsContext db, CancellationToken ct)
    {
        var ids = picks.Select(p => p.ShowId).ToList();
        var shows = await db.Shows.AsNoTracking().Where(s => ids.Contains(s.ShowId))
            .Select(s => new { s.ShowId, s.Title, s.PosterUrl }).ToDictionaryAsync(s => s.ShowId, ct);

        return picks
            .Where(p => shows.ContainsKey(p.ShowId))
            .Select(p => new RecommendedShowDto(p.ShowId, shows[p.ShowId].Title, shows[p.ShowId].PosterUrl, p.Score, p.Reason))
            .ToList();
    }
}
