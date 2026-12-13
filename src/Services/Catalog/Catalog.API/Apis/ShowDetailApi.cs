using Catalog.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;

namespace Catalog.API.Apis;

/// <summary>
/// A show as its page reads it (seasons, cast, makers, where to watch, the episodes either side of now), one of its
/// seasons, and one episode. Public, like the rest of the catalog (<see cref="CatalogApi"/>).
/// </summary>
public static class ShowDetailApi
{
    public static void MapShowDetailApi(this RouteGroupBuilder api)
    {
        api.MapGet("/shows/{id:guid}", GetShowAsync);
        api.MapGet("/shows/{id:guid}/seasons/{number:int}", GetSeasonAsync);
        api.MapGet("/episodes/{id:guid}", GetEpisodeAsync);
    }

    /// <summary>
    /// Show details are cached in this process only, for a minute. The sync worker's tag invalidations didn't reach a
    /// copy in Redis: Catalog.API served a corrected network and summary unchanged for over 2 minutes after the worker
    /// invalidated the tag. In memory, every change shows within a minute.
    /// </summary>
    private static async Task<Results<Ok<ShowDetailDto>, NotFound>> GetShowAsync(
        Guid id, CatalogContext db, HybridCache cache, string? region, TimeProvider time, CancellationToken ct)
    {
        region = string.IsNullOrWhiteSpace(region) ? "US" : region.ToUpperInvariant();

        var detail = await cache.GetOrCreateAsync(
            CacheKeys.Show(id, region),
            async token => await LoadShowAsync(id, region, db, time, token),
            new HybridCacheEntryOptions { Expiration = TimeSpan.FromMinutes(1), Flags = HybridCacheEntryFlags.DisableDistributedCache },
            tags: [CacheKeys.ShowTag(id)],
            cancellationToken: ct);

        return detail is null ? TypedResults.NotFound() : TypedResults.Ok(detail);
    }

    private static async Task<ShowDetailDto?> LoadShowAsync(Guid id, string region, CatalogContext db, TimeProvider time, CancellationToken ct)
    {
        var show = await db.Shows.AsNoTracking()
            .Include(s => s.Seasons)
            .Include(s => s.Episodes)
            .Include(s => s.Cast).ThenInclude(c => c.Person)
            .Include(s => s.WatchProviders.Where(w => w.Region == region))
            .AsSplitQuery()
            .SingleOrDefaultAsync(s => s.Id == id, ct);

        if (show is null)
        {
            return null;
        }

        var now = time.GetUtcNow();
        var bySeason = show.Episodes.GroupBy(e => e.SeasonNumber).ToDictionary(g => g.Key, g => g.ToList());

        EpisodeDto Labeled(Episode e) => e.ToDto(CatalogMappings.LabelFor(e, bySeason[e.SeasonNumber]));

        var creatives = await db.Creatives.AsNoTracking()
            .Where(c => c.ShowId == id)
            .Include(c => c.Person)
            .OrderBy(c => c.Order)
            .ToListAsync(ct);
        var creativeIds = creatives.Select(c => c.PersonId).ToList();
        var otherShows = (await db.Creatives.AsNoTracking()
                .Where(c => creativeIds.Contains(c.PersonId) && c.ShowId != id)
                .Join(db.Shows, c => c.ShowId, s => s.Id, (c, s) => new { c.PersonId, s.Id, s.Title, s.Popularity })
                .ToListAsync(ct))
            .ToLookup(x => x.PersonId);

        var trails = await CharacterApi.TrailLengthsAsync(db, show.Cast.Select(c => (c.PersonId, c.Person.Name, c.Character)).ToList(), ct);

        var next = show.Episodes
            .Where(e => e.AirsAtUtc > now)
            .OrderBy(e => e.AirsAtUtc)
            .FirstOrDefault();
        var last = show.Episodes
            .Where(e => e.AirsAtUtc <= now)
            .OrderByDescending(e => e.AirsAtUtc)
            .FirstOrDefault();

        // The country's rows are JustWatch's when it knows the show there; its linking rules want its name beside them.
        var justWatch = await db.JustWatchListings.AsNoTracking().FirstOrDefaultAsync(l => l.ShowId == id && l.Region == region && l.Found, ct);

        return new ShowDetailDto(
            show.Id,
            show.Title,
            show.Overview,
            show.PosterUrl,
            show.BackdropUrl,
            show.FirstAirDate,
            show.Status,
            show.Network,
            show.Genres,
            show.Seasons
                .OrderBy(s => s.Number)
                .Select(s => new SeasonSummaryDto(s.Number, s.Name, bySeason.GetValueOrDefault(s.Number)?.Count ?? 0, s.PremieresAtUtc))
                .ToList(),
            show.Cast
                .OrderBy(c => c.Order)
                .Select(c => new CastMemberDto(c.Person.Name, c.Character, c.Person.PhotoUrl, c.PersonId, trails.GetValueOrDefault(c.PersonId)))
                .ToList(),
            region,
            show.WatchProviders
                .OrderBy(w => w.Type).ThenBy(w => w.ProviderName)
                .Select(w => CatalogApi.WatchLinkFor(w, show.Title))
                .ToList(),
            next is null ? null : Labeled(next),
            last is null ? null : Labeled(last),
            creatives
                .Select(c => new CreativeDto(c.PersonId, c.Person.Name, c.Person.PhotoUrl, c.Roles, CareerDto.For(c.Person, show.Title),
                    otherShows[c.PersonId].OrderByDescending(o => o.Popularity).Select(o => new ShowRefDto(o.Id, o.Title)).ToList()))
                .ToList(),
            show.BannerUrl,
            await NanogenreApi.RefsAsync(db, show.Nanogenres, ct),
            show.Source,
            show.ExternalId,
            justWatch is null ? null : JustWatchSite + justWatch.Path,
            TmdbRatingOf(show));
    }

    private const string JustWatchSite = "https://www.justwatch.com";

    /// <summary>
    /// Fewer TMDB votes than this say too little to show.
    /// </summary>
    private const int MinTmdbVotes = 10;

    /// <summary>
    /// TMDB's rating of the show, to one decimal, once enough have voted; null before, and for a show TMDB doesn't know.
    /// </summary>
    private static TmdbRatingDto? TmdbRatingOf(Show show) =>
        show is { TmdbId: { } id, TmdbRating: { } average, TmdbVotes: >= MinTmdbVotes and var votes }
            ? new TmdbRatingDto(Math.Round(average, 1), votes, $"https://www.themoviedb.org/tv/{id}")
            : null;

    private static async Task<Results<Ok<SeasonDetailDto>, NotFound>> GetSeasonAsync(
        Guid id, int number, CatalogContext db, CancellationToken ct)
    {
        var season = await db.Seasons.AsNoTracking().SingleOrDefaultAsync(s => s.ShowId == id && s.Number == number, ct);
        if (season is null)
        {
            return TypedResults.NotFound();
        }

        var episodes = await db.Episodes.AsNoTracking()
            .Where(e => e.ShowId == id && e.SeasonNumber == number)
            .OrderBy(e => e.EpisodeNumber)
            .ToListAsync(ct);

        return TypedResults.Ok(new SeasonDetailDto(
            id, season.Number, season.Name, season.Overview, season.PremieresAtUtc,
            episodes.Select(e => e.ToDto(CatalogMappings.LabelFor(e, episodes))).ToList()));
    }

    private static async Task<Results<Ok<EpisodeDto>, NotFound>> GetEpisodeAsync(Guid id, CatalogContext db, CancellationToken ct)
    {
        var episode = await db.Episodes.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, ct);
        if (episode is null)
        {
            return TypedResults.NotFound();
        }

        var season = await db.Episodes.AsNoTracking()
            .Where(e => e.ShowId == episode.ShowId && e.SeasonNumber == episode.SeasonNumber)
            .ToListAsync(ct);

        return TypedResults.Ok(episode.ToDto(CatalogMappings.LabelFor(episode, season)));
    }
}
