using System.Reflection;
using Catalog.API.Services;
using Catalog.Data;
using Microsoft.EntityFrameworkCore;
using OpenFeature;
using TvTracker;

namespace Catalog.API.Apis;

// The catalog's section of the ops dashboard (CatalogOpsStats): counts, the semantic index, the backfills,
// nanogenres, universes, flags, data quality, overrides and the Wikimedia fetches.
public static partial class OpsApi
{
    private static async Task<CatalogOpsStats> GetCatalogStatsAsync(
        CatalogContext db, string model, Universes universes, IFeatureClient features, DateTimeOffset now, CancellationToken ct)
    {
        var shows = await db.Shows.CountAsync(ct);
        var current = await db.ShowEmbeddings
            .CountAsync(e => e.Model == model && db.Shows.Any(s => s.Id == e.ShowId && e.EmbeddedAtUtc >= s.LastSyncedAtUtc), ct);
        var embedded = await db.ShowEmbeddings.CountAsync(ct);

        var topActors = await db.Cast
            .GroupBy(c => c.PersonId)
            .Select(g => new { PersonId = g.Key, Shows = g.Count() })
            .OrderByDescending(g => g.Shows)
            .Take(10)
            .ToListAsync(ct);
        var actorIds = topActors.Select(a => a.PersonId).ToList();
        var people = await db.People.Where(p => actorIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var credits = await db.Cast
            .Where(c => actorIds.Contains(c.PersonId))
            .Join(db.Shows, c => c.ShowId, s => s.Id, (c, s) => new { c.PersonId, s.Title, s.Popularity })
            .ToListAsync(ct);

        var indexedIds = db.ShowEmbeddings.Where(e => e.Model == model).Select(e => e.ShowId);

        return new CatalogOpsStats(
            Shows: shows,
            ShowsByStatus: await db.Shows.GroupBy(s => s.Status).Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.Key.ToString(), g => g.Count, ct),
            Seasons: await db.Seasons.CountAsync(ct),
            Episodes: await db.Episodes.CountAsync(ct),
            UpcomingEpisodes: await db.Episodes.CountAsync(e => e.AirsAtUtc > now, ct),
            People: await db.People.CountAsync(ct),
            PeopleWithDetails: await db.People.CountAsync(p => p.ExternalId != null, ct),
            CastCredits: await db.Cast.CountAsync(ct),
            SemanticIndex: new SemanticIndexStats(model, current, embedded - current, shows - embedded,
                await db.ShowEmbeddings.MaxAsync(e => (DateTime?)e.EmbeddedAtUtc, ct)),
            ShowsDueForRefresh: await db.Shows.CountAsync(s => s.NextRefreshAtUtc <= now.UtcDateTime, ct),
            LastSyncedAtUtc: await db.Shows.MaxAsync(s => (DateTime?)s.LastSyncedAtUtc, ct),
            // EF can't group the elements of an array column, so unnest it in SQL.
            TopGenres: await db.Database
                .SqlQueryRaw<OpsGenre>(
                    "SELECT genre AS \"Genre\", COUNT(*)::int AS \"Shows\" FROM shows, unnest(\"Genres\") AS genre " +
                    "GROUP BY genre ORDER BY 2 DESC, 1 LIMIT 8")
                .ToListAsync(ct),
            RecentShows: await db.Shows
                .OrderByDescending(s => s.CreatedAtUtc)
                .Take(8)
                .Select(s => new OpsRecentShow(s.Id, s.Title, s.PosterUrl, s.Network, s.Status.ToString(), s.CreatedAtUtc, indexedIds.Contains(s.Id)))
                .ToListAsync(ct),
            TopActors: topActors
                .Where(a => people.ContainsKey(a.PersonId))
                .Select(a => new OpsActor(a.PersonId, people[a.PersonId].Name, people[a.PersonId].PhotoUrl, a.Shows,
                    credits.Where(c => c.PersonId == a.PersonId).OrderByDescending(c => c.Popularity).Select(c => c.Title).Take(4).ToList()))
                .ToList(),
            Backfills: await GetBackfillsAsync(db, now, ct),
            Nanogenres: new OpsNanogenres(
                await db.Nanogenres.CountAsync(ct),
                await db.Nanogenres.CountAsync(n => n.Source == "cluster", ct),
                await db.Shows.CountAsync(s => s.Nanogenres.Count > 0, ct),
                await db.Nanogenres.MaxAsync(n => (DateTime?)n.ComputedAtUtc, ct),
                await db.Nanogenres.OrderByDescending(n => n.ShowCount).ThenBy(n => n.Name).Take(6)
                    .Select(n => new OpsNamedCount(n.Name, n.ShowCount)).ToListAsync(ct)),
            Universes: await GetUniversesAsync(db, universes, ct),
            Flags: await GetFlagsAsync(features, ct),
            DataQuality: await GetDataQualityAsync(db, ct),
            Overrides: await GetOverridesAsync(db, ct),
            Wikimedia: await GetWikimediaAsync(db, now, ct));
    }

    private static async Task<OpsWikimedia> GetWikimediaAsync(CatalogContext db, DateTimeOffset now, CancellationToken ct)
    {
        var refreshed = now.UtcDateTime.AddDays(-60);
        var monthAgo = now.UtcDateTime.AddDays(-30);
        return new OpsWikimedia(
            await db.QuoteSources.CountAsync(ct),
            await db.QuoteSources.CountAsync(q => q.Page != null, ct),
            await db.QuoteSources.CountAsync(q => q.Page != null && q.FetchedAtUtc >= refreshed, ct),
            await db.Quotes.CountAsync(ct),
            await db.Quotes.Where(q => q.EpisodeNumber != null)
                .Select(q => new { q.ShowId, q.SeasonNumber, q.EpisodeNumber }).Distinct().CountAsync(ct),
            await db.QuoteSources.MaxAsync(q => q.FetchedAtUtc, ct),
            // The lookups find shows by their TVmaze id, so they cover only TVmaze's shows.
            await db.Shows.CountAsync(s => s.Source == CatalogSources.TvMaze, ct),
            await db.SettingLookups.CountAsync(l => l.CheckedAtUtc >= monthAgo, ct),
            await db.Settings.Where(s => s.Kind == ShowSettingKinds.Set).Select(s => s.ShowId).Distinct().CountAsync(ct),
            await db.Settings.Where(s => s.Kind == ShowSettingKinds.Filmed).Select(s => s.ShowId).Distinct().CountAsync(ct),
            await db.Settings.Select(s => s.PlaceId).Distinct().CountAsync(ct),
            await db.SettingLookups.MaxAsync(l => (DateTime?)l.CheckedAtUtc, ct));
    }

    private static async Task<OpsOverrides> GetOverridesAsync(CatalogContext db, CancellationToken ct) =>
        new(await db.Overrides.CountAsync(ct),
            await db.Overrides.Select(o => o.ShowId).Distinct().CountAsync(ct),
            await db.Overrides.GroupBy(o => o.Field).ToDictionaryAsync(g => g.Key, g => g.Count(), ct));

    private static async Task<OpsDataQuality> GetDataQualityAsync(CatalogContext db, CancellationToken ct) =>
        (await db.Database.SqlQueryRaw<OpsDataQuality>("""
            WITH aired AS (
                SELECT * FROM episodes WHERE "SeasonNumber" > 0 AND "AirsAtUtc" <= now()
            )
            SELECT
                (SELECT COUNT(*)::int FROM aired) AS "AiredEpisodes",
                (SELECT COUNT(*)::int FROM aired WHERE "ExternalRating" IS NOT NULL) AS "Rated",
                (SELECT COUNT(*)::int FROM aired WHERE coalesce("RuntimeMinutes", 0) = 0) AS "WithoutRuntime",
                (SELECT COUNT(*)::int FROM aired WHERE "Title" ~* '^(tba|tbd|episode [0-9]+)$') AS "PlaceholderTitles",
                (SELECT COUNT(*)::int FROM (SELECT 1 FROM episodes GROUP BY "ShowId", "SeasonNumber", "EpisodeNumber" HAVING COUNT(*) > 1) d) AS "DuplicateNumbers",
                (SELECT COUNT(*)::int FROM (SELECT 1 FROM aired GROUP BY "ShowId", "SeasonNumber"
                    HAVING MAX("EpisodeNumber") <> COUNT(DISTINCT "EpisodeNumber")) g) AS "SeasonsWithGaps",
                (SELECT COUNT(*)::int FROM shows WHERE cardinality("Genres") = 0) AS "ShowsWithoutGenres",
                (SELECT COUNT(*)::int FROM shows s WHERE NOT EXISTS (SELECT 1 FROM episodes e WHERE e."ShowId" = s."Id")) AS "ShowsWithoutEpisodes"
            """).ToListAsync(ct)).Single();

    private static async Task<OpsBackfills> GetBackfillsAsync(CatalogContext db, DateTimeOffset now, CancellationToken ct)
    {
        var monthAgo = now.UtcDateTime.AddDays(-30);
        var actors = db.People.Where(p => p.ExternalId != null && db.Cast.Any(c => c.PersonId == p.Id));
        return new OpsBackfills(
            await actors.CountAsync(ct),
            await actors.CountAsync(p => p.CastCreditsRefreshedAtUtc >= monthAgo, ct),
            await db.CastCredits.CountAsync(ct),
            await db.People.MaxAsync(p => p.CastCreditsRefreshedAtUtc, ct),
            await db.Shows.CountAsync(s => s.CreativesImported, ct),
            await db.People.CountAsync(p => p.CareerRefreshedAtUtc != null, ct));
    }

    /// <summary>
    /// The universe map's size and largest universes; null if it can't be built right now.
    /// </summary>
    private static async Task<OpsUniverses?> GetUniversesAsync(CatalogContext db, Universes universes, CancellationToken ct)
    {
        var map = await universes.GetAsync(ct);
        var largest = map.Universes.OrderByDescending(u => u.Shows.Count).Take(6).ToList();
        var ids = largest.SelectMany(u => u.Shows).ToList();
        var shows = await db.Shows.AsNoTracking().Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
        return new OpsUniverses(
            map.Universes.Count,
            map.UniverseOfShow.Count,
            largest
                .Where(u => u.Shows.All(shows.ContainsKey))
                .Select(u =>
                {
                    var members = u.Shows.Select(id => shows[id]).ToList();
                    return new OpsNamedCount(UniverseApi.Name(members, UniverseApi.Hub(members, u.Links)), members.Count);
                })
                .ToList(),
            TrailCharacters(map));
    }

    /// <summary>
    /// Distinct characters on the map's links: per actor, names that are the same character count once.
    /// </summary>
    private static int TrailCharacters(UniverseMap map) =>
        map.Universes.SelectMany(u => u.Links).SelectMany(l => l.Characters)
            .GroupBy(c => c.PersonId)
            .Sum(person => person.Select(c => c.Character).Aggregate(new List<string>(), (distinct, name) =>
            {
                if (!distinct.Any(d => Universes.SameCharacter(d, name)))
                {
                    distinct.Add(name);
                }
                return distinct;
            }).Count);

    /// <summary>
    /// Every flag in <see cref="FeatureFlags"/>, as flagd answers for a signed-out caller.
    /// </summary>
    private static async Task<List<OpsFlag>> GetFlagsAsync(IFeatureClient features, CancellationToken ct)
    {
        var keys = typeof(FeatureFlags).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();
        var flags = new List<OpsFlag>();
        foreach (var key in keys)
        {
            flags.Add(new OpsFlag(key, await features.IsOnAsync(key, cancellationToken: ct)));
        }
        return flags;
    }
}
