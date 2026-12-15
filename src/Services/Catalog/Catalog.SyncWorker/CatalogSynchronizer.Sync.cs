using Catalog.Data;
using Catalog.SyncWorker.Providers;
using Microsoft.EntityFrameworkCore;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;

namespace Catalog.SyncWorker;

public sealed partial class CatalogSynchronizer
{
    private async Task SyncShowAsync(ProviderShow p, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var nowUtc = now.UtcDateTime;

        var show = await db.Shows
            .Include(s => s.Seasons)
            .Include(s => s.Episodes)
            .Include(s => s.Cast).ThenInclude(c => c.Person)
            .Include(s => s.Creatives).ThenInclude(c => c.Person)
            .Include(s => s.WatchProviders)
            .AsSplitQuery()
            .SingleOrDefaultAsync(s => s.Source == provider.Name && s.ExternalId == p.ExternalId, ct);

        var isNew = show is null;
        if (show is not null && await db.Overrides.AsNoTracking().Where(o => o.ShowId == show.Id).ToListAsync(ct) is { Count: > 0 } overrides)
        {
            p = CatalogOverrides.Apply(p, overrides, show.Episodes.ToDictionary(e => e.Id, e => e.ExternalId));
        }
        // What the provider (and the overrides) leave empty, from Wikidata when the gap-fill job found it.
        if (show is not null && (string.IsNullOrWhiteSpace(p.Overview) || string.IsNullOrWhiteSpace(p.Network) || p.FirstAirDate is null || string.IsNullOrWhiteSpace(p.PosterUrl)))
        {
            p = Supplement.CatalogSupplements.Fill(p, await db.Supplements.AsNoTracking().FirstOrDefaultAsync(s => s.ShowId == show.Id, ct));
        }
        if (show is null)
        {
            show = new Show
            {
                Id = Guid.CreateVersion7(),
                Source = provider.Name,
                ExternalId = p.ExternalId,
                Title = p.Title,
                Status = p.Status,
                CreatedAtUtc = nowUtc
            };
            db.Shows.Add(show);
        }

        var oldStatus = show.Status;
        var events = new List<IntegrationEvent>();
        var scheduled = new List<Episode>();

        // Details
        var detailsChanged = isNew
            || show.Title != p.Title
            || show.Overview != p.Overview
            || show.PosterUrl != p.PosterUrl
            || (!p.ImagesMissing && (show.BackdropUrl != p.BackdropUrl || show.BannerUrl != p.BannerUrl))
            || show.Network != p.Network
            || show.FirstAirDate != p.FirstAirDate
            || !show.Genres.SequenceEqual(p.Genres)
            || !show.Keywords.SequenceEqual(p.Keywords)
            || !show.SimilarExternalIds.SequenceEqual(p.SimilarExternalIds)
            || show.ExternalRating != p.Rating
            || Math.Abs(show.Popularity - p.Popularity) >= 5;

        show.Title = p.Title;
        show.Overview = p.Overview;
        show.PosterUrl = p.PosterUrl;
        if (!p.ImagesMissing)
        {
            show.BackdropUrl = p.BackdropUrl;
            show.BannerUrl = p.BannerUrl;
        }
        show.Network = p.Network;
        show.FirstAirDate = p.FirstAirDate;
        if (p.ImdbId is not null && show.ImdbId is not null && p.ImdbId != show.ImdbId)
        {
            // What was looked up by the old id was about another show. TMDB's rating goes, and the show is due to be
            // asked about again there and at JustWatch.
            (show.TmdbId, show.TmdbRating, show.TmdbVotes, show.TmdbCheckedAtUtc) = (null, null, null, null);
            foreach (var listing in await db.JustWatchListings.Where(l => l.ShowId == show.Id).ToListAsync(ct))
            {
                listing.CheckedAtUtc = DateTime.UnixEpoch;
            }
        }
        // Kept when the provider has none this time: JustWatch is asked by it.
        show.ImdbId = p.ImdbId ?? show.ImdbId;
        show.Genres = p.Genres.ToList();
        show.Keywords = p.Keywords.ToList();
        show.Popularity = p.Popularity;
        show.ExternalRating = p.Rating;
        show.SimilarExternalIds = p.SimilarExternalIds.ToList();
        show.SimilarShowIds = await ResolveSimilarAsync(p.SimilarExternalIds, ct);
        show.Status = StatusOf(p, time.GetUtcNow());

        if (!p.CastMissing)
        {
            detailsChanged |= await SyncCastAsync(show, p.Cast, ct);
        }
        if (p.Creatives is { } creatives)
        {
            // A show imported before creatives were counts as changed once, so consumers get them with ShowUpdated.
            detailsChanged |= await SyncCreativesAsync(show, creatives, ct) || !show.CreativesImported;
            show.CreativesImported = true;
        }
        // A country JustWatch knows the show in keeps JustWatch's rows; the provider's guess is for the others.
        var justWatched = isNew ? [] : await db.JustWatchListings.Where(l => l.ShowId == show.Id && l.Found).Select(l => l.Region).ToListAsync(ct);
        SyncWatchProviders(show, p.WatchOptions.Where(o => !justWatched.Contains(o.Region)).ToList());

        // Seasons
        foreach (var ps in p.Seasons)
        {
            var season = show.Seasons.FirstOrDefault(s => s.Number == ps.Number);
            if (season is null)
            {
                show.Seasons.Add(new Season
                {
                    Id = Guid.CreateVersion7(),
                    ShowId = show.Id,
                    Number = ps.Number,
                    Name = ps.Name,
                    Overview = ps.Overview,
                    PremieresAtUtc = ps.PremieresAtUtc
                });

                if (!isNew)
                {
                    events.Add(new SeasonAnnouncedIntegrationEvent(show.Id, show.Title, ps.Number, ps.PremieresAtUtc));
                }
            }
            else
            {
                season.Name = ps.Name;
                season.Overview = ps.Overview;
                season.PremieresAtUtc = ps.PremieresAtUtc;
            }
        }

        // Episodes
        var existingEpisodes = show.Episodes.ToDictionary(e => e.ExternalId);
        foreach (var pe in p.Episodes)
        {
            if (!existingEpisodes.TryGetValue(pe.ExternalId, out var episode))
            {
                episode = new Episode
                {
                    Id = Guid.CreateVersion7(),
                    ShowId = show.Id,
                    ExternalId = pe.ExternalId,
                    SeasonNumber = pe.SeasonNumber,
                    EpisodeNumber = pe.EpisodeNumber,
                    Title = pe.Title,
                    Overview = pe.Overview,
                    AirsAtUtc = pe.AirsAtUtc,
                    RuntimeMinutes = pe.RuntimeMinutes,
                    ExternalRating = pe.Rating,
                    // Episodes that had already aired when imported never trigger "new episode" alerts.
                    AiredPublished = pe.AirsAtUtc <= now
                };
                show.Episodes.Add(episode);
                scheduled.Add(episode);
                continue;
            }

            var changed = episode.Title != pe.Title
                || episode.Overview != pe.Overview
                || episode.AirsAtUtc != pe.AirsAtUtc
                || episode.RuntimeMinutes != pe.RuntimeMinutes
                || episode.ExternalRating != pe.Rating
                || episode.SeasonNumber != pe.SeasonNumber
                || episode.EpisodeNumber != pe.EpisodeNumber;

            if (!changed)
            {
                continue;
            }

            if (episode.AirsAtUtc != pe.AirsAtUtc && pe.AirsAtUtc > now)
            {
                // Rescheduled into the future: alert again when it airs.
                episode.AiredPublished = false;
            }

            episode.Title = pe.Title;
            episode.Overview = pe.Overview;
            episode.AirsAtUtc = pe.AirsAtUtc;
            episode.RuntimeMinutes = pe.RuntimeMinutes;
            episode.ExternalRating = pe.Rating;
            episode.SeasonNumber = pe.SeasonNumber;
            episode.EpisodeNumber = pe.EpisodeNumber;
            scheduled.Add(episode);
        }

        // Show-level events go first so consumers know the show before its episodes.
        var showEvents = new List<IntegrationEvent>();
        if (isNew)
        {
            showEvents.Add(ShowAdded(show));
        }
        else
        {
            if (detailsChanged)
            {
                showEvents.Add(ShowUpdated(show));
            }
            if (oldStatus != show.Status)
            {
                showEvents.Add(new ShowStatusChangedIntegrationEvent(show.Id, show.Title, oldStatus, show.Status));
            }
        }

        events.AddRange(scheduled.Chunk(EpisodesScheduledIntegrationEvent.MaxEpisodes).Select(batch => EpisodesScheduled(show, batch)));

        foreach (var e in showEvents.Concat(events))
        {
            outbox.Add(e);
        }

        show.LastSyncedAtUtc = nowUtc;
        show.NextRefreshAtUtc = NextRefresh(show.Status, p.Episodes.Select(e => e.AirsAtUtc), nowUtc);

        await db.SaveChangesAsync(ct);
        await outbox.PublishAddedAsync(ct);

        await cache.RemoveByTagAsync(CacheKeys.ShowTag(show.Id), ct);
        if (isNew || detailsChanged)
        {
            await cache.RemoveAsync(CacheKeys.Trending, ct);
        }

        ShowSynced(logger,
            show.Title, show.ExternalId, isNew, showEvents.Count + events.Count);
    }

    /// <summary>
    /// Updates the cast in place. Returns true if it changed.
    /// </summary>
    private async Task<bool> SyncCastAsync(Show show, IReadOnlyList<ProviderCastMember> cast, CancellationToken ct)
    {
        var changed = false;
        var wanted = cast.Select((c, i) => (Member: c, Order: i)).ToDictionary(x => x.Member.Name, x => x);

        foreach (var existing in show.Cast.ToList())
        {
            if (!wanted.ContainsKey(existing.Person.Name))
            {
                show.Cast.Remove(existing);
                changed = true;
            }
        }

        foreach (var (name, (member, order)) in wanted)
        {
            var existing = show.Cast.FirstOrDefault(c => c.Person.Name == name);

            // People stored before the provider's id was kept were matched by name, so one row may hold two actors
            // who share a name. When the stored person isn't this provider id, resolve the right one; if that's a
            // different row, re-point the credit to it.
            var person = existing is not null && (member.Person is null || existing.Person.ExternalId == member.Person.ExternalId)
                ? existing.Person
                : await GetOrCreatePersonAsync(member.Name, member.PhotoUrl, member.Person, ct);
            if (existing is not null && existing.PersonId != person.Id)
            {
                show.Cast.Remove(existing);
                existing = null;
            }

            if (existing is null)
            {
                show.Cast.Add(new CastMember
                {
                    ShowId = show.Id,
                    PersonId = person.Id,
                    Person = person,
                    Character = member.Character,
                    CharacterExternalIds = member.CharacterExternalIds.ToList(),
                    Order = order
                });
                changed = true;
                continue;
            }

            // Existing cast too, so details added later (or corrected) reach people already in the catalog.
            UpdatePerson(person, member.PhotoUrl, member.Person);

            if (existing.Character != member.Character
                || existing.Order != order
                || !existing.CharacterExternalIds.SequenceEqual(member.CharacterExternalIds))
            {
                existing.Character = member.Character;
                existing.CharacterExternalIds = member.CharacterExternalIds.ToList();
                existing.Order = order;
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>
    /// Finds the person by the provider's id; else by name among people without one (adopting it), so earlier rows
    /// keyed by name gain the id; else creates them. Without a provider id, matches by name only.
    /// </summary>
    private async Task<Person> GetOrCreatePersonAsync(string name, string? photoUrl, ProviderPerson? details, CancellationToken ct)
    {
        Person? person;
        if (details?.ExternalId is { } externalId)
        {
            person = db.People.Local.FirstOrDefault(p => p.ExternalId == externalId)
                ?? await db.People.FirstOrDefaultAsync(p => p.ExternalId == externalId, ct)
                ?? db.People.Local.FirstOrDefault(p => p.Name == name && p.ExternalId == null)
                ?? await db.People.FirstOrDefaultAsync(p => p.Name == name && p.ExternalId == null, ct);
        }
        else
        {
            person = db.People.Local.FirstOrDefault(p => p.Name == name)
                ?? await db.People.FirstOrDefaultAsync(p => p.Name == name, ct);
        }

        if (person is null)
        {
            person = new Person { Id = Guid.CreateVersion7(), Name = name };
            db.People.Add(person);
        }

        UpdatePerson(person, photoUrl, details);
        return person;
    }

    /// <summary>
    /// Replaces the show's creatives with the provider's. People are matched like cast (by provider id), so someone
    /// who acts in one show and produces another is one person.
    /// </summary>
    /// <returns>Whether anything changed.</returns>
    private async Task<bool> SyncCreativesAsync(Show show, IReadOnlyList<ProviderCreative> creatives, CancellationToken ct)
    {
        var changed = false;
        var wanted = new List<(Person Person, ProviderCreative Creative)>();
        foreach (var creative in creatives)
        {
            var person = await GetOrCreatePersonAsync(creative.Name, creative.PhotoUrl, creative.Person, ct);
            if (wanted.All(w => w.Person.Id != person.Id))
            {
                wanted.Add((person, creative));
            }
        }

        foreach (var existing in show.Creatives.Where(c => wanted.All(w => w.Person.Id != c.PersonId)).ToList())
        {
            show.Creatives.Remove(existing);
            changed = true;
        }

        foreach (var (order, (person, creative)) in wanted.Index())
        {
            var existing = show.Creatives.FirstOrDefault(c => c.PersonId == person.Id);
            if (existing is null)
            {
                show.Creatives.Add(new ShowCreative { ShowId = show.Id, PersonId = person.Id, Person = person, Roles = creative.Roles.ToList(), Order = order });
                changed = true;
            }
            else if (!existing.Roles.SequenceEqual(creative.Roles) || existing.Order != order)
            {
                existing.Roles = creative.Roles.ToList();
                existing.Order = order;
                changed = true;
            }
        }

        return changed;
    }

    private static void UpdatePerson(Person person, string? photoUrl, ProviderPerson? details)
    {
        if (photoUrl is not null)
        {
            person.PhotoUrl = photoUrl;
        }

        if (details is not null)
        {
            person.ExternalId = details.ExternalId;
            person.Birthday = details.Birthday;
            person.Deathday = details.Deathday;
            person.Gender = details.Gender;
            person.Country = details.Country;
        }
    }

    private static void SyncWatchProviders(Show show, IReadOnlyList<ProviderWatchOption> options)
    {
        show.WatchProviders.RemoveAll(w => w.Source == WatchSource.Catalog);
        foreach (var o in options.DistinctBy(o => (o.Region, o.ProviderName, o.Type)))
        {
            show.WatchProviders.Add(new WatchProvider
            {
                Id = Guid.CreateVersion7(),
                ShowId = show.Id,
                Region = o.Region,
                ProviderName = o.ProviderName,
                Type = o.Type,
                Url = o.Url
            });
        }
    }

    private async Task<List<Guid>> ResolveSimilarAsync(IReadOnlyList<string> externalIds, CancellationToken ct)
    {
        if (externalIds.Count == 0)
        {
            return [];
        }

        var ids = externalIds.ToList();
        var found = await db.Shows
            .Where(s => s.Source == provider.Name && ids.Contains(s.ExternalId))
            .Select(s => new { s.Id, s.ExternalId })
            .ToListAsync(ct);

        // Keep the provider's order (most similar first).
        return ids
            .Select(id => found.FirstOrDefault(f => f.ExternalId == id)?.Id)
            .OfType<Guid>()
            .ToList();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Synced {Title} ({ExternalId}): new={IsNew}, events={EventCount}")]
    private static partial void ShowSynced(ILogger logger, string title, string externalId, bool isNew, int eventCount);
}
