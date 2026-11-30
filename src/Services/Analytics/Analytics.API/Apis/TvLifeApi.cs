using System.Security.Claims;
using Analytics.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using TvTracker;

namespace Analytics.API.Apis;

/// <summary>
/// Your life in TV (see <see cref="TvLife"/>), computed on request from the catalog copy and the caller's own watches.
/// </summary>
public static class TvLifeApi
{
    public static void MapTvLifeApi(this RouteGroupBuilder api) =>
        api.MapGet("/me/tv-life", GetAsync).RequireFeature(FeatureFlags.TvLife);

    /// <param name="born">The viewer's birth year.</param>
    /// <param name="tz">The caller's time zone (IANA id, from their profile); UTC when missing or unknown.</param>
    private static async Task<Results<Ok<TvLifeDto>, ValidationProblem>> GetAsync(
        int born, ClaimsPrincipal user, AnalyticsContext db, TimeProvider time, string? tz = null, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        if (born < TvLife.EarliestBirthYear || born > now.Year)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["born"] = [$"Use a year from {TvLife.EarliestBirthYear} to {now.Year}."] });
        }
        var userId = user.GetUserId();
        var zone = Viewer.Zone(tz);


        // The viewer's watches in their calendar, bulk marks left out of minutes and firsts (they say when a back catalog was marked).
        var rows = await db.Watches.AsNoTracking()
            .Where(w => w.UserId == userId)
            .Join(db.Episodes, w => w.EpisodeId, e => e.EpisodeId, (w, e) => new { w.ShowId, w.WatchedAtUtc, Minutes = e.RuntimeMinutes ?? 0 })
            .ToListAsync(ct);
        var bulk = ShowFactRules.BulkMarks(rows, r => r.ShowId, r => r.WatchedAtUtc);
        var watches = rows.Where(r => !bulk.Contains((r.ShowId, r.WatchedAtUtc)))
            .Select(r => (r.ShowId, Year: ViewerRules.Local(r.WatchedAtUtc, zone).Year, r.Minutes))
            .ToList();
        var watchedShows = rows.Select(r => r.ShowId).ToHashSet();

        // The first and last regular episode of every catalog show still on air in the year they were born or later,
        // from one aggregate, and of the shows they watched whenever those ran: one that ended before they were born
        // is still the oldest thing they've seen.
        var bornAt = new DateTimeOffset(born, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var watchedIds = watchedShows.ToList();
        var runs = await db.Episodes.AsNoTracking().AiredRegular(now)
            .GroupBy(e => e.ShowId)
            .Select(g => new { ShowId = g.Key, First = g.Min(e => e.AirsAtUtc)!.Value, Last = g.Max(e => e.AirsAtUtc)!.Value })
            .Where(r => r.Last >= bornAt || watchedIds.Contains(r.ShowId))
            .ToListAsync(ct);
        // Those shows and the ones they watched, with what the page shows of each and no more (not the whole table).
        var wanted = runs.Select(r => r.ShowId).Concat(watchedShows).Distinct().ToList();
        var shows = await db.Shows.AsNoTracking().Where(s => wanted.Contains(s.ShowId))
            .Select(s => new ShowCopy { ShowId = s.ShowId, Title = s.Title, PosterUrl = s.PosterUrl, ExternalRating = s.ExternalRating, Popularity = s.Popularity, Status = s.Status })
            .ToDictionaryAsync(s => s.ShowId, ct);
        var progress = await Viewer.ProgressAsync(db, userId, now, null, ct);

        var finished = progress.Values.Where(p => p.AllWatched && p.LastWatchedAtUtc is not null)
            .ToLookup(p => ViewerRules.Local(p.LastWatchedAtUtc!.Value, zone).Year, p => p.ShowId);

        return TypedResults.Ok(TvLife.Of(born, now.Year, runs.Select(r => new TvLife.Run(r.ShowId, r.First, r.Last)).ToList(), shows, watches,
            watchedShows, finished));
    }
}
