using Catalog.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Catalog.API.Apis;

/// <summary>
/// The air schedule: the episodes airing in a range of days. Public, like the rest of the catalog
/// (<see cref="CatalogApi"/>).
/// </summary>
public static class ScheduleApi
{
    public static void MapScheduleApi(this RouteGroupBuilder api) =>
        api.MapGet("/schedule", GetScheduleAsync);

    /// <summary>
    /// Episodes airing between <paramref name="from"/> and <paramref name="to"/> (UTC), optionally for given shows.
    /// </summary>
    private static async Task<Results<Ok<List<ScheduleItemDto>>, BadRequest<string>>> GetScheduleAsync(
        CatalogContext db, DateTimeOffset from, DateTimeOffset to, string? showIds, CancellationToken ct)
    {
        if (to <= from || to - from > TimeSpan.FromDays(62))
        {
            return TypedResults.BadRequest("'to' must be after 'from' and the range at most 62 days.");
        }

        var fromUtc = from.ToUniversalTime();
        var toUtc = to.ToUniversalTime();

        var query = db.Episodes.AsNoTracking().Where(e => e.AirsAtUtc >= fromUtc && e.AirsAtUtc < toUtc);
        if (!string.IsNullOrWhiteSpace(showIds))
        {
            var ids = CatalogApi.ParseIds(showIds);
            query = query.Where(e => ids.Contains(e.ShowId));
        }

        var items = await query
            .OrderBy(e => e.AirsAtUtc)
            .Join(db.Shows, e => e.ShowId, s => s.Id, (e, s) => new { Episode = e, s.Title, s.PosterUrl })
            .Take(500)
            .ToListAsync(ct);

        return TypedResults.Ok(items
            .Select(i => new ScheduleItemDto(i.Episode.ShowId, i.Title, i.PosterUrl, i.Episode.ToDto()))
            .ToList());
    }
}
