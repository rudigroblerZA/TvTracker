using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Research.API.Services;
using Research.Data;

namespace Research.API.Apis;

// Gather, and a workspace's sources: adding a page by address, including or leaving out a source, removing one.
public static partial class ResearchApi
{
    private static async Task<Results<Ok<WorkspaceDto>, NotFound>> GatherAsync(
        Guid showId, ClaimsPrincipal user, Researchers researchers, ResearchContext db, CatalogReader catalog, WikimediaSource wikimedia,
        TmdbSource tmdb, InsightDrafter drafter, TimeProvider time, CancellationToken ct)
    {
        if (!researchers.Allowed(user) || await catalog.GetShowAsync(showId, ct) is not { } show)
        {
            return TypedResults.NotFound();
        }

        var notes = await GatherSourcesAsync(db, show, wikimedia, tmdb, time.GetUtcNow().UtcDateTime, ct);
        return TypedResults.Ok(await WorkspaceAsync(db, show, notes, drafter, tmdb, ct));
    }

    /// <summary>
    /// Reads Wikidata, Wikipedia and (with a key) TMDB for the show, replacing what an earlier gather found (pages added
    /// by address stay), and saves; what couldn't be read comes back as notes. Shared by the gather endpoint and the
    /// research assistant. The assistant's gather (<paramref name="byModerator"/> false) doesn't stamp the workspace as
    /// changed: only a moderator's changes, and the assistant's finished preparation, do (see <see cref="ResearchAssistant"/>).
    /// </summary>
    internal static async Task<List<string>> GatherSourcesAsync(ResearchContext db, CatalogShow show, WikimediaSource wikimedia, TmdbSource tmdb,
        DateTime now, CancellationToken ct, bool byModerator = true)
    {
        var showId = show.Id;
        var (found, notes) = await wikimedia.GatherAsync(show, ct);
        if (!tmdb.Configured)
        {
            notes.Add("TMDB is off: set Research:TmdbApiKey to include it.");
        }
        else
        {
            try
            {
                if (await tmdb.GatherAsync(show, found, ct) is { } record)
                {
                    found.Add(record);
                }
                else
                {
                    notes.Add("TMDB has no match for this show.");
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                notes.Add($"TMDB didn't answer ({ex.Message}).");
            }
        }

        var dossier = await EnsureDossierAsync(db, show, now, ct, touch: byModerator);
        dossier.GatheredAtUtc = now;
        var gatheredKinds = SourceKinds.Gathered.ToArray();
        var stale = await db.Sources.Where(s => s.ShowId == showId && gatheredKinds.Contains(s.Kind)).ToListAsync(ct);
        var staleIds = stale.Select(s => s.Id).ToList();
        db.Candidates.RemoveRange(await db.Candidates.Where(c => staleIds.Contains(c.SourceId)).ToListAsync(ct));
        db.Sources.RemoveRange(stale);
        foreach (var source in found)
        {
            AddSource(db, showId, source, now);
        }
        await db.SaveChangesAsync(ct);
        return notes;
    }

    private static async Task<Results<Ok<WorkspaceDto>, NotFound, ValidationProblem>> AddSourceAsync(
        Guid showId, AddSourceRequest request, ClaimsPrincipal user, Researchers researchers, ResearchContext db, CatalogReader catalog,
        WebPageSource pages, InsightDrafter drafter, TmdbSource tmdb, TimeProvider time, CancellationToken ct)
    {
        if (!researchers.Allowed(user) || await catalog.GetShowAsync(showId, ct) is not { } show)
        {
            return TypedResults.NotFound();
        }

        var (page, problem) = await pages.FetchAsync(request.Url ?? "", ct);
        if (page is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["url"] = [problem!] });
        }

        var now = time.GetUtcNow().UtcDateTime;
        await EnsureDossierAsync(db, show, now, ct);
        AddSource(db, showId, page, now);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await WorkspaceAsync(db, show, [], drafter, tmdb, ct));
    }

    private static async Task<Results<NoContent, NotFound>> IncludeAsync(
        Guid showId, Guid sourceId, IncludeRequest request, ClaimsPrincipal user, Researchers researchers, ResearchContext db, TimeProvider time,
        CancellationToken ct)
    {
        if (!researchers.Allowed(user) || await db.Sources.SingleOrDefaultAsync(s => s.Id == sourceId && s.ShowId == showId, ct) is not { } source)
        {
            return TypedResults.NotFound();
        }
        source.Included = request.Included;
        await TouchAsync(db, showId, time, ct);
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, NotFound>> RemoveSourceAsync(
        Guid showId, Guid sourceId, ClaimsPrincipal user, Researchers researchers, ResearchContext db, TimeProvider time, CancellationToken ct)
    {
        if (!researchers.Allowed(user) || await db.Sources.SingleOrDefaultAsync(s => s.Id == sourceId && s.ShowId == showId, ct) is not { } source)
        {
            return TypedResults.NotFound();
        }
        db.Candidates.RemoveRange(await db.Candidates.Where(c => c.SourceId == sourceId).ToListAsync(ct));
        db.Sources.Remove(source);
        await TouchAsync(db, showId, time, ct);
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static void AddSource(ResearchContext db, Guid showId, FoundSource found, DateTime now)
    {
        var source = new ResearchSource
        {
            Id = Guid.CreateVersion7(),
            ShowId = showId,
            Kind = found.Kind,
            Url = Text.Clip(found.Url, 2048),
            Title = Text.Clip(found.Title, 500),
            Excerpt = Text.Clip(found.Excerpt, ResearchSource.MaxExcerpt),
            RetrievedAtUtc = now
        };
        db.Sources.Add(source);
        foreach (var (key, value) in found.Facts.Where(f => ResearchFacts.Validate(f.Key, f.Value) is null))
        {
            db.Candidates.Add(new FactCandidate { Id = Guid.CreateVersion7(), ShowId = showId, SourceId = source.Id, Key = key, Value = value });
        }
    }
}
