using System.Security.Claims;
using Catalog.API.Services;
using Catalog.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using TvTracker;

namespace Catalog.API.Apis;

/// <param name="Key">The client's handle for the show (its TheTVDB id or title), given back unchanged.</param>
/// <param name="Episodes">The season and episode numbers the client has watches for, to get their ids.</param>
public record HistoryShowRequest(string Key, string? TvdbId, string? Title, int? Year, IReadOnlyList<HistoryEpisodeNumber> Episodes,
    string? ImdbId = null)
    : ResolveShowRequest(Key, TvdbId, Title, Year, ImdbId);

public record HistoryEpisodeNumber(int Season, int Number);

public record HistoryResolveRequest(IReadOnlyList<HistoryShowRequest> Shows);

/// <param name="Outcome">"found", "imported", "not-found", "failed" (try that show again later) or "later" (not reached in
/// this call's time; send it again).</param>
/// <param name="Episodes">The ids of the requested episodes the catalog has; a number it lacks is left out.</param>
public record HistoryShowDto(string Key, Guid? ShowId, string? Title, string? PosterUrl, string Outcome, IReadOnlyList<HistoryEpisodeDto> Episodes);

public record HistoryEpisodeDto(int Season, int Number, Guid EpisodeId);

public record HistoryResolveResult(IReadOnlyList<HistoryShowDto> Shows);

/// <summary>
/// Bring your history: turns the shows and episode numbers of a TV Time, TV Time Out, Trakt or IMDb export into catalog
/// ids, so the page can mark them watched in Tracking with their original dates. The sync worker finds each show by IMDb
/// or TheTVDB id or title and imports it when the catalog lacks it (<see cref="CatalogImportClient.ResolveAsync"/>); this maps the result to
/// catalog show and episode ids by season and episode number.
/// <list type="bullet">
/// <item><b>Small batches:</b> at most <see cref="HistoryImports.MaxShows"/> shows a call, since a show the catalog
/// lacks costs two provider calls on a shared limiter; the page walks an export in batches and shows progress.</item>
/// <item><b>Signed in and rate limited</b> like search: it can import shows.</item>
/// <item><b>Nothing of the user's is kept:</b> the catalog never sees the watches; Tracking does.</item>
/// </list>
/// </summary>
public static class HistoryImportApi
{
    public static void MapHistoryImportApi(this RouteGroupBuilder api) =>
        api.MapPost("/history/resolve", ResolveAsync)
            .RequireAuthorization()
            .RequireRateLimiting(SearchRateLimiting.Policy)
            .RequireFeature(FeatureFlags.HistoryImport);

    private static async Task<Results<Ok<HistoryResolveResult>, BadRequest<string>, ProblemHttpResult>> ResolveAsync(HistoryResolveRequest request, ClaimsPrincipal user,
        CatalogContext db, CatalogImportClient importer, IConfiguration configuration, CancellationToken ct)
    {
        if (request.Shows is not { Count: > 0 and <= HistoryImports.MaxShows })
        {
            return TypedResults.BadRequest($"Give 1 to {HistoryImports.MaxShows} shows.");
        }

        IReadOnlyList<ResolvedShow> resolved;
        try
        {
            resolved = await importer.ResolveAsync(request.Shows, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            // The sync worker, which asks the provider, is down, refused or took too long: say so, instead of an
            // unexplained 500.
            return TypedResults.Problem("Shows can't be looked up right now. Try again in a few minutes.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        var externalIds = resolved.Where(r => r.ExternalId is not null).Select(r => r.ExternalId!).Distinct().ToList();
        var source = CatalogSources.Configured(configuration);
        var shows = await db.Shows.AsNoTracking()
            .Where(s => s.Source == source && externalIds.Contains(s.ExternalId))
            .Select(s => new { s.ExternalId, s.Id, s.Title, s.PosterUrl })
            .ToDictionaryAsync(s => s.ExternalId, ct);
        // Episodes only for shows with watches to place; a follow-only show (plan to watch, stopped) asks for none.
        var withEpisodes = request.Shows.Where(s => s.Episodes.Count > 0).Select(s => s.Key).ToHashSet();
        var showIds = resolved.Where(r => r.ExternalId is not null && withEpisodes.Contains(r.Key) && shows.ContainsKey(r.ExternalId))
            .Select(r => shows[r.ExternalId!].Id).Distinct().ToList();
        var episodes = await db.Episodes.AsNoTracking()
            .Where(e => showIds.Contains(e.ShowId))
            .Select(e => new { e.ShowId, e.SeasonNumber, e.EpisodeNumber, e.Id })
            .ToListAsync(ct);
        var byNumber = episodes.GroupBy(e => e.ShowId)
            .ToDictionary(g => g.Key, g => g.GroupBy(e => (e.SeasonNumber, e.EpisodeNumber)).ToDictionary(x => x.Key, x => x.First().Id));

        var result = request.Shows.Select(wanted =>
        {
            var r = resolved.FirstOrDefault(x => x.Key == wanted.Key);
            if (r?.ExternalId is null || !shows.TryGetValue(r.ExternalId, out var show))
            {
                return new HistoryShowDto(wanted.Key, null, null, null, r?.Outcome ?? "failed", []);
            }
            var numbers = byNumber.GetValueOrDefault(show.Id) ?? [];
            var found = wanted.Episodes
                .Select(n => numbers.TryGetValue((n.Season, n.Number), out var id) ? new HistoryEpisodeDto(n.Season, n.Number, id) : null)
                .OfType<HistoryEpisodeDto>().ToList();
            return new HistoryShowDto(wanted.Key, show.Id, show.Title, show.PosterUrl, r.Outcome, found);
        }).ToList();
        return TypedResults.Ok(new HistoryResolveResult(result));
    }
}
