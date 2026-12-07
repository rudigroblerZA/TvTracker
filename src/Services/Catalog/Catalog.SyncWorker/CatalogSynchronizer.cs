using Catalog.Data;
using Catalog.SyncWorker.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Catalog.SyncWorker;

/// <summary>
/// Brings catalogdb in line with the provider and publishes an event for every change it finds.
/// Events are written to the outbox in the same SaveChanges as the data, then published.
/// </summary>
public sealed partial class CatalogSynchronizer(
    CatalogContext db,
    ICatalogProvider provider,
    IIntegrationEventOutbox outbox,
    HybridCache cache,
    TimeProvider time,
    ILogger<CatalogSynchronizer> logger)
{
    private const int RefreshBatchSize = 50;

    /// <summary>
    /// A show the provider calls airing, with nothing aired for this long and nothing coming, is presumed ended.
    /// </summary>
    private const int PresumedEndedAfterYears = 4;

    /// <summary>
    /// Imports featured shows that aren't in the catalog yet.
    /// </summary>
    public async Task<int> ImportFeaturedAsync(CancellationToken ct)
    {
        var externalIds = await provider.GetFeaturedShowIdsAsync(ct);
        return await ImportMissingAsync(externalIds, ct);
    }

    /// <summary>
    /// Imports the provider's best matches for a title search that aren't in the catalog yet,
    /// so Catalog.API's search can find them. Returns how many shows were imported.
    /// </summary>
    public async Task<int> ImportSearchResultsAsync(string query, int limit, CancellationToken ct)
    {
        var externalIds = await provider.SearchShowIdsAsync(query, limit, ct);
        return await ImportMissingAsync(externalIds, ct);
    }

    private async Task<int> ImportMissingAsync(IReadOnlyList<string> externalIds, CancellationToken ct)
    {
        var ids = externalIds.ToList();
        var existing = await db.Shows
            .Where(s => s.Source == provider.Name && ids.Contains(s.ExternalId))
            .Select(s => s.ExternalId)
            .ToListAsync(ct);

        var imported = 0;
        foreach (var externalId in ids.Except(existing))
        {
            try
            {
                if ((await ImportNewAsync(externalId, ct)).Outcome == ImportOutcome.Imported)
                {
                    imported++;
                }
            }
            catch (HttpRequestException ex)
            {
                // The provider failing one show (it happens per show in an outage) shouldn't stop the rest importing.
                ImportFailed(logger, ex, externalId);
            }
        }

        return imported;
    }

    /// <summary>
    /// Applies the provider's current details of a show already fetched (e.g. to backfill new fields).
    /// </summary>
    public Task RefreshAsync(ProviderShow show, CancellationToken ct) => SyncShowAsync(show, ct);

    /// <summary>
    /// Imports one show by the provider's id, unless the catalog already has it.
    /// </summary>
    public async Task<ImportResult> ImportShowAsync(string externalId, CancellationToken ct) =>
        await db.Shows.Where(s => s.Source == provider.Name && s.ExternalId == externalId).Select(s => s.Title).FirstOrDefaultAsync(ct) is { } title
            ? new ImportResult(ImportOutcome.AlreadyInCatalog, title)
            : await ImportNewAsync(externalId, ct);

    private async Task<ImportResult> ImportNewAsync(string externalId, CancellationToken ct)
    {
        var show = await provider.GetShowAsync(externalId, ct);
        if (show is null)
        {
            return new ImportResult(ImportOutcome.NotFound, null);
        }

        try
        {
            await SyncShowAsync(show, ct);
            return new ImportResult(ImportOutcome.Imported, show.Title);
        }
        catch (DbUpdateException ex)
        {
            if (!await ShowExistsAsync(externalId, ct))
            {
                throw;
            }

            // A concurrent import (the hourly sync or another search) added it first; nothing to do.
            ImportedConcurrently(logger, ex, externalId);
            return new ImportResult(ImportOutcome.AlreadyInCatalog, show.Title);
        }
    }

    private async Task<bool> ShowExistsAsync(string externalId, CancellationToken ct)
    {
        // The failed SaveChanges left the show's entities tracked; drop them before querying again.
        db.ChangeTracker.Clear();
        return await db.Shows.AnyAsync(s => s.Source == provider.Name && s.ExternalId == externalId, ct);
    }

    /// <summary>
    /// Refreshes shows whose refresh time has come: shows the provider changed (<see cref="ProviderChanges"/>), followed
    /// shows promptly, and the rest on <see cref="NextRefresh"/>'s schedule.
    /// </summary>
    public async Task<int> RefreshDueAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;

        var due = await db.Shows
            .Where(s => s.Source == provider.Name && s.NextRefreshAtUtc <= now)
            .OrderBy(s => s.NextRefreshAtUtc)
            .Select(s => new { s.Id, s.ExternalId })
            .Take(RefreshBatchSize)
            .ToListAsync(ct);

        foreach (var item in due)
        {
            ProviderShow? providerShow;
            try
            {
                providerShow = await provider.GetShowAsync(item.ExternalId, ct);
            }
            catch (HttpRequestException ex)
            {
                // One show the provider is failing shouldn't hold up the rest of the queue; try it again in an hour.
                RefreshFailed(logger, ex, item.ExternalId);
                await db.Shows.Where(s => s.Id == item.Id)
                    .ExecuteUpdateAsync(u => u.SetProperty(s => s.NextRefreshAtUtc, now.AddHours(1)), ct);
                continue;
            }

            if (providerShow is null)
            {
                ShowGone(logger, item.ExternalId);
                await db.Shows.Where(s => s.Id == item.Id)
                    .ExecuteUpdateAsync(u => u.SetProperty(s => s.NextRefreshAtUtc, now.AddDays(7)), ct);
                continue;
            }

            await SyncShowAsync(providerShow, ct);
        }

        return due.Count;
    }

    /// <summary>
    /// Resolves "similar shows" that refer to shows imported after the show itself,
    /// and publishes ShowUpdated when the list grows.
    /// </summary>
    public async Task<int> ResolveSimilarShowsAsync(CancellationToken ct)
    {
        var candidates = await db.Shows
            .Include(s => s.Cast).ThenInclude(c => c.Person)
            .Where(s => s.SimilarShowIds.Count < s.SimilarExternalIds.Count)
            .ToListAsync(ct);

        var updated = 0;
        foreach (var show in candidates)
        {
            var resolved = await ResolveSimilarAsync(show.SimilarExternalIds, ct);
            if (resolved.Count == show.SimilarShowIds.Count)
            {
                continue;
            }

            show.SimilarShowIds = resolved;
            outbox.Add(ShowUpdated(show));
            updated++;
        }

        if (updated > 0)
        {
            await db.SaveChangesAsync(ct);
            await outbox.PublishAddedAsync(ct);
            foreach (var show in candidates)
            {
                await cache.RemoveByTagAsync(CacheKeys.ShowTag(show.Id), ct);
            }
        }

        return updated;
    }

    /// <summary>
    /// The provider's status, except that a show it still calls airing with no episode for
    /// <see cref="PresumedEndedAfterYears"/> years and nothing scheduled is presumed ended. TVmaze leaves some finished
    /// shows "Running" for years (Girls, last aired 2017; Peaky Blinders, 2022), often with an undated, empty next
    /// season, which therefore doesn't count as coming. A scheduled episode, a TBA one, or a dated season brings the
    /// show back to airing on its next refresh.
    /// <para>
    /// A TBA episode is an undated one after the last dated episode: Wikidata leaves many past episodes undated (66 of
    /// Friends' 236 have a date), and those aren't still to come. A show with no dated episode at all goes by its
    /// premiere.
    /// </para>
    /// </summary>
    internal static ShowStatus StatusOf(ProviderShow p, DateTimeOffset now)
    {
        var lastDated = p.Episodes.Where(e => e.AirsAtUtc is not null)
            .MaxBy(e => (e.SeasonNumber, e.EpisodeNumber));
        bool Tba(ProviderEpisode e) => e.AirsAtUtc is null
            && (lastDated is null || (e.SeasonNumber, e.EpisodeNumber).CompareTo((lastDated.SeasonNumber, lastDated.EpisodeNumber)) > 0);
        if (p.Status != ShowStatus.Airing
            || p.Episodes.Any(e => Tba(e) || e.AirsAtUtc > now)
            || p.Seasons.Any(s => s.PremieresAtUtc > now))
        {
            return p.Status;
        }

        var last = p.Episodes.Max(e => e.AirsAtUtc)
            ?? (p.FirstAirDate is { } premiere ? new DateTimeOffset(premiere.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : null);
        return last < now.AddYears(-PresumedEndedAfterYears) ? ShowStatus.Ended : p.Status;
    }

    /// <summary>
    /// When to look at a show again if the provider's update list doesn't say it changed first (<see cref="ProviderChanges"/>):
    /// a safety net, since the list catches every change to a show or its episodes.
    /// <list type="bullet">
    /// <item><b>Just aired</b> (an episode in the last <see cref="SettlingDays"/> days): every <see cref="SettlingRefreshDays"/>
    /// days, since episode ratings come from viewers' votes after airing and may not mark the show changed.</item>
    /// <item><b>Running:</b> weekly. <b>Ended or cancelled:</b> monthly.</item>
    /// </list>
    /// It was daily and weekly before the update list: about 590 of 887 shows a day, when 76 had changed.
    /// </summary>
    internal static DateTime NextRefresh(ShowStatus status, IEnumerable<DateTimeOffset?> airTimes, DateTime nowUtc) =>
        status is ShowStatus.Ended or ShowStatus.Cancelled ? nowUtc.AddDays(30)
        : airTimes.Any(a => a is { } at && at.UtcDateTime <= nowUtc && at.UtcDateTime > nowUtc.AddDays(-SettlingDays)) ? nowUtc.AddDays(SettlingRefreshDays)
        : nowUtc.AddDays(7);

    private const int SettlingDays = 14;
    private const int SettlingRefreshDays = 3;

    /// <summary>
    /// Stores an accepted correction and applies it now, publishing the episode's change like a refresh would.
    /// Returns false when the show or episode isn't in the catalog.
    /// </summary>
    public async Task<bool> AddOverrideAsync(CatalogOverride o, CancellationToken ct)
    {
        var show = await db.Shows.Include(s => s.Episodes).SingleOrDefaultAsync(s => s.Id == o.ShowId, ct);
        if (show is null || o.EpisodeId is { } episodeId && show.Episodes.All(e => e.Id != episodeId))
        {
            return false;
        }

        // An override sent again under the same id takes the new value (and counts as the latest, since later
        // overrides of a field win).
        o.CreatedAtUtc = time.GetUtcNow().UtcDateTime;
        if (await db.Overrides.FindAsync([o.Id], ct) is { } existing)
        {
            existing.Value = o.Value;
            existing.CreatedAtUtc = o.CreatedAtUtc;
            o = existing;
        }
        else
        {
            db.Overrides.Add(o);
        }
        // Show fields (summary, network, premiere) live only in the catalog; no other service copies them.
        if (CatalogOverrides.ApplyTo(show, o) && o.EpisodeId is { } changed)
        {
            outbox.Add(EpisodesScheduled(show, show.Episodes.Where(e => e.Id == changed)));
        }
        await db.SaveChangesAsync(ct);
        await outbox.PublishAddedAsync(ct);
        await cache.RemoveByTagAsync(CacheKeys.ShowTag(show.Id), ct);
        OverrideApplied(logger, o.Id, show.Title, o.Field);
        return true;
    }

    /// <summary>
    /// Removes a correction; the show's next refresh (due now) brings the provider's value back.
    /// </summary>
    public async Task<bool> RemoveOverrideAsync(Guid id, CancellationToken ct)
    {
        if (await db.Overrides.FindAsync([id], ct) is not { } o)
        {
            return false;
        }
        db.Overrides.Remove(o);
        await db.Shows.Where(s => s.Id == o.ShowId).ExecuteUpdateAsync(s => s.SetProperty(x => x.NextRefreshAtUtc, time.GetUtcNow().UtcDateTime), ct);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Removes the values the retired Research service put on shows (<see cref="RetiredResearch"/>), so the provider's
    /// come back on each show's next refresh (due now). Safe to run again: a second run finds none.
    /// </summary>
    public async Task<int> RemoveRetiredResearchOverridesAsync(CancellationToken ct)
    {
        var onShows = await db.Overrides.AsNoTracking()
            .Where(o => o.EpisodeId == null)
            .Select(o => new { o.Id, o.ShowId, o.Field })
            .ToListAsync(ct);
        var ids = onShows.Where(o => o.Id == RetiredResearch.OverrideId(o.ShowId, o.Field)).Select(o => o.Id).ToList();
        var removed = 0;
        foreach (var id in ids)
        {
            if (await RemoveOverrideAsync(id, ct))
            {
                removed++;
            }
        }
        return removed;
    }

    /// <summary>
    /// Publishes EpisodeAired for episodes whose air time has passed.
    /// </summary>
    public async Task<int> PublishAiredEpisodesAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();

        var aired = await db.Episodes
            .Where(e => !e.AiredPublished && e.AirsAtUtc != null && e.AirsAtUtc <= now)
            .OrderBy(e => e.AirsAtUtc)
            .Take(200)
            .Join(db.Shows, e => e.ShowId, s => s.Id, (e, s) => new { Episode = e, ShowTitle = s.Title })
            .ToListAsync(ct);

        foreach (var item in aired)
        {
            var e = item.Episode;
            e.AiredPublished = true;
            outbox.Add(new EpisodeAiredIntegrationEvent(e.ShowId, item.ShowTitle, e.Id, e.SeasonNumber, e.EpisodeNumber, e.Title));
        }

        if (aired.Count > 0)
        {
            await db.SaveChangesAsync(ct);
            await outbox.PublishAddedAsync(ct);
            foreach (var showId in aired.Select(a => a.Episode.ShowId).Distinct())
            {
                await cache.RemoveByTagAsync(CacheKeys.ShowTag(showId), ct);
            }
        }

        return aired.Count;
    }

    /// <summary>
    /// Republishes every show (as ShowAdded, with its current details and cast) and its episodes (EpisodesScheduled),
    /// so a service added after shows were imported can build its copy. Consumers upsert, so others just see the
    /// same data again. SeasonAnnounced isn't replayed: Notifications would re-send "new season" alerts.
    /// </summary>
    public async Task<int> ReplayAllAsync(CancellationToken ct)
    {
        const int batchSize = 20;
        var ids = await db.Shows.OrderBy(s => s.Id).Select(s => s.Id).ToListAsync(ct);

        foreach (var batch in ids.Chunk(batchSize))
        {
            var shows = await db.Shows
                .Include(s => s.Episodes)
                .Include(s => s.Cast).ThenInclude(c => c.Person)
                .Include(s => s.Creatives).ThenInclude(c => c.Person)
                .AsSplitQuery()
                .Where(s => batch.Contains(s.Id))
                .ToListAsync(ct);

            foreach (var show in shows)
            {
                outbox.Add(ShowAdded(show));
                foreach (var episodes in show.Episodes.OrderBy(e => e.SeasonNumber).ThenBy(e => e.EpisodeNumber).Chunk(EpisodesScheduledIntegrationEvent.MaxEpisodes))
                {
                    outbox.Add(EpisodesScheduled(show, episodes));
                }
            }

            await db.SaveChangesAsync(ct);
            await outbox.PublishAddedAsync(ct);
            db.ChangeTracker.Clear();
        }

        // Careers last, so consumers know the shows' creatives first (they're independent rows anyway).
        foreach (var careers in CareerEvents(await db.People.AsNoTracking().Where(p => p.CareerShows != null).ToListAsync(ct)))
        {
            outbox.Add(careers);
        }
        await db.SaveChangesAsync(ct);
        await outbox.PublishAddedAsync(ct);

        // Actors' roles across the provider (the reunion radar), in batches: there are thousands of rows.
        var actors = await db.People.AsNoTracking().Where(p => p.CastCreditsRefreshedAtUtc != null).ToListAsync(ct);
        foreach (var batch in actors.Chunk(PeopleCastCreditsUpdatedIntegrationEvent.MaxPeople))
        {
            var personIds = batch.Select(p => p.Id).ToList();
            var credits = (await db.CastCredits.AsNoTracking().Where(c => personIds.Contains(c.PersonId)).ToListAsync(ct)).ToLookup(c => c.PersonId);
            outbox.Add(CastCreditsEvent(batch.Select(p => (p, credits[p.Id]))));
            await db.SaveChangesAsync(ct);
            await outbox.PublishAddedAsync(ct);
        }

        ShowsReplayed(logger, ids.Count);
        return ids.Count;
    }

    /// <summary>
    /// Moves a show to the front of the refresh queue (used when someone follows it).
    /// </summary>
    public Task MarkForRefreshAsync(Guid showId, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        return db.Shows
            .Where(s => s.Id == showId && s.NextRefreshAtUtc > now)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.NextRefreshAtUtc, now), ct);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't import show {ExternalId}; skipping it")]
    private static partial void ImportFailed(ILogger logger, Exception exception, string externalId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Show {ExternalId} was imported concurrently")]
    private static partial void ImportedConcurrently(ILogger logger, Exception exception, string externalId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't refresh show {ExternalId}; retrying in an hour")]
    private static partial void RefreshFailed(ILogger logger, Exception exception, string externalId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Provider no longer has show {ExternalId}; skipping for a week")]
    private static partial void ShowGone(ILogger logger, string externalId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Override {Id} applied to {Show}: {Field}")]
    private static partial void OverrideApplied(ILogger logger, Guid id, string show, string field);

    [LoggerMessage(Level = LogLevel.Information, Message = "Replayed {Count} shows")]
    private static partial void ShowsReplayed(ILogger logger, int count);
}
