using Analytics.API.Services;
using Analytics.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Caching.Hybrid;
using TvTracker;

namespace Analytics.API.Apis;

public static partial class TasteMatchApi
{
    /// <summary>
    /// A done match's share card. <paramref name="size"/> is "story" (1080×1920) or "link" (1200×630, the default: what a
    /// pasted link shows). 404 for a match that isn't done, as for one that doesn't exist.
    /// </summary>
    internal static async Task<Results<FileContentHttpResult, NotFound>> CardAsync(
        string token, AnalyticsContext db, HybridCache cache, IHttpClientFactory clients, Branding brand, TimeProvider time, HttpContext http,
        string? size = null, CancellationToken ct = default)
    {
        // Read every time, so a deleted match's card stops being served at once; only the drawing is kept.
        if (await FindAsync(db, token, time, ct) is not { Result: not null } match || ResultOf(match) is not { } result)
        {
            return TypedResults.NotFound();
        }

        var shape = string.Equals(size, "story", StringComparison.OrdinalIgnoreCase) ? MatchCardSize.Story : MatchCardSize.Link;
        var png = await cache.GetOrCreateAsync($"analytics:match-card:{match.Token}:{shape}:{brand.AppName}", async cancel =>
            {
                var (shows, label) = TasteMatch.CardShows(result);
                // A few more than fit are fetched, so a poster that can't be had gives its place to the next too.
                var posters = await Task.WhenAll(shows.Take(TasteMatch.MaxCardShows * 2).Select(s => PosterAsync(clients, s.PosterUrl!, cancel)));
                var drawn = posters.OfType<byte[]>().Take(TasteMatch.MaxCardShows).ToList();
                return MatchCard.Render(new MatchCardContent(MatchCard.NameOr(match.InviterDisplayName, "A friend"), MatchCard.NameOr(match.FriendDisplayName, "A friend"),
                    result.Score, result.Line, drawn, drawn.Count > 0 ? label : null, brand.AppName), shape);
            },
            new HybridCacheEntryOptions { Expiration = CardKeptFor, LocalCacheExpiration = CardKeptFor }, cancellationToken: ct);

        // Short, so a deleted match's card doesn't outlive it by long in a browser or a preview service.
        http.Response.Headers.CacheControl = "public, max-age=600";
        return TypedResults.File(png, "image/png");
    }

    /// <summary>
    /// A poster's bytes, or null when it can't be had quickly: the card is drawn without it. Only https addresses are
    /// fetched (they come from the catalog's provider, and nothing else should be reachable from here).
    /// </summary>
    private static async Task<byte[]?> PosterAsync(IHttpClientFactory clients, string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps)
        {
            return null;
        }
        try
        {
            using var response = await clients.CreateClient(PosterClient).GetAsync(address, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxPosterBytes
                || response.Content.Headers.ContentType?.MediaType?.StartsWith("image/", StringComparison.Ordinal) != true)
            {
                return null;
            }
            // Read no further than the cap: a body with no declared length can be any size.
            await using var body = await response.Content.ReadAsStreamAsync(ct);
            using var kept = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await body.ReadAsync(buffer, ct)) > 0)
            {
                if (kept.Length + read > MaxPosterBytes)
                {
                    return null;
                }
                kept.Write(buffer, 0, read);
            }
            return kept.ToArray();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }
}
