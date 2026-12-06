using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Research.API.Services;
using Research.Data;
using TvTracker;

namespace Research.API.Apis;

/// <summary>
/// Research: moderators enrich a show from extra sources and save it as the trusted record.
/// <list type="number">
/// <item><b>Gather</b> reads Wikidata, Wikipedia and (with a key) TMDB, replacing what an earlier gather found; pages
/// added by address stay.</item>
/// <item><b>Facts:</b> each source offers values; the moderator keeps the catalog's, picks a source's or types one.</item>
/// <item><b>Draft</b> asks the local model, in the background (<see cref="DraftQueue"/>), for an insight from the
/// included sources, citing them [n]; the moderator edits it.</item>
/// <item><b>Save</b> writes a new version, the trusted record, and applies its catalog fields (summary, network, premiere
/// date) as overrides first: if the catalog refuses or is down, nothing is saved, so the record and the catalog agree.
/// A catalog field dropped from a later version goes back to the provider's value.</item>
/// </list>
/// Everything but the saved record's read is for moderators (<c>Admin:Users</c> and <c>Moderation:Users</c>); anyone
/// else gets 404, which the UI uses to know whether to show the way in.
/// The routes, the reads and what the steps share are here; gathering and sources are in ResearchApi.Sources.cs,
/// drafting in ResearchApi.Drafts.cs and saving in ResearchApi.Save.cs.
/// </summary>
public static partial class ResearchApi
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly string[] KindOrder = [SourceKinds.Wikidata, SourceKinds.Wikipedia, SourceKinds.Tmdb, SourceKinds.Url];

    public static void MapResearchApi(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/shows/{showId:guid}/research", GetSavedAsync).RequireFeature(FeatureFlags.Research);

        var api = app.MapGroup("/api/v1/research").RequireAuthorization().RequireFeature(FeatureFlags.Research);
        api.MapGet("", ListAsync);
        api.MapGet("/{showId:guid}", GetWorkspaceAsync);
        api.MapPost("/{showId:guid}/gather", GatherAsync);
        api.MapPost("/{showId:guid}/sources", AddSourceAsync);
        api.MapPut("/{showId:guid}/sources/{sourceId:guid}", IncludeAsync);
        api.MapDelete("/{showId:guid}/sources/{sourceId:guid}", RemoveSourceAsync);
        api.MapPost("/{showId:guid}/draft", DraftAsync);
        api.MapPut("/{showId:guid}/draft", KeepDraftAsync);
        api.MapPost("/{showId:guid}/save", SaveAsync);
    }

    /// <summary>
    /// The trusted record: the latest saved version. Public, like the show page it's on.
    /// </summary>
    private static async Task<Results<Ok<SavedResearchDto>, NotFound>> GetSavedAsync(Guid showId, ResearchContext db, CancellationToken ct) =>
        await LatestAsync(db, showId, ct) is { } saved ? TypedResults.Ok(ToDto(saved)) : TypedResults.NotFound();

    private static async Task<Results<Ok<List<ResearchedShowDto>>, NotFound>> ListAsync(
        ClaimsPrincipal user, Researchers researchers, ResearchContext db, CancellationToken ct)
    {
        if (!researchers.Allowed(user))
        {
            return TypedResults.NotFound();
        }
        var dossiers = await db.Dossiers.AsNoTracking().Where(d => d.UpdatedAtUtc > DateTime.UnixEpoch)
            .OrderByDescending(d => d.UpdatedAtUtc).Take(200).ToListAsync(ct);
        var ids = dossiers.Select(d => d.ShowId).ToList();
        var latest = await db.Saved.AsNoTracking().Where(s => ids.Contains(s.ShowId))
            .GroupBy(s => s.ShowId).Select(g => g.OrderByDescending(s => s.Version).Select(s => new { s.ShowId, s.Version, s.SavedAtUtc }).First())
            .ToDictionaryAsync(s => s.ShowId, ct);
        return TypedResults.Ok(dossiers.Select(d => new ResearchedShowDto(d.ShowId, d.ShowTitle,
            latest.TryGetValue(d.ShowId, out var s) ? s.Version : null, latest.TryGetValue(d.ShowId, out var t) ? t.SavedAtUtc : null, d.UpdatedAtUtc)).ToList());
    }

    private static async Task<Results<Ok<WorkspaceDto>, NotFound>> GetWorkspaceAsync(
        Guid showId, ClaimsPrincipal user, Researchers researchers, ResearchContext db, CatalogReader catalog, InsightDrafter drafter,
        TmdbSource tmdb, CancellationToken ct)
    {
        if (!researchers.Allowed(user) || await catalog.GetShowAsync(showId, ct) is not { } show)
        {
            return TypedResults.NotFound();
        }
        return TypedResults.Ok(await WorkspaceAsync(db, show, [], drafter, tmdb, ct));
    }

    private static async Task<WorkspaceDto> WorkspaceAsync(ResearchContext db, CatalogShow show, List<string> notes, InsightDrafter drafter,
        TmdbSource tmdb, CancellationToken ct)
    {
        var dossier = await db.Dossiers.AsNoTracking().SingleOrDefaultAsync(d => d.ShowId == show.Id, ct);
        var sources = await db.Sources.AsNoTracking().Where(s => s.ShowId == show.Id).ToListAsync(ct);
        var numbers = Number(sources).ToDictionary(x => x.Source.Id, x => x.Number);
        var candidates = await db.Candidates.AsNoTracking().Where(c => c.ShowId == show.Id).ToListAsync(ct);
        var saved = await LatestAsync(db, show.Id, ct);
        var savedFacts = saved is null ? [] : JsonSerializer.Deserialize<List<SavedFact>>(saved.Facts, Json) ?? [];
        var versions = await db.Saved.AsNoTracking().Where(s => s.ShowId == show.Id).OrderByDescending(s => s.Version)
            .Select(s => new VersionDto(s.Version, s.SavedAtUtc, s.SavedByName)).ToListAsync(ct);
        var titles = sources.ToDictionary(s => s.Id, s => s.Title);

        var facts = ResearchFacts.All.Select(definition =>
        {
            var savedFact = savedFacts.FirstOrDefault(f => f.Key == definition.Key);
            var savedValue = savedFact?.Value;
            var catalogValue = ResearchFacts.FromCatalog(definition.Key, show);
            var options = new List<FactOptionDto>();
            if (savedValue is not null)
            {
                // Keeps its citation: the source it was saved from if that's still included, else one that says the
                // same now. A gather replaces sources, and a re-save would otherwise drop the citation.
                var included = sources.Where(s => s.Included).Select(s => s.Id).ToHashSet();
                var sourceId = savedFact!.SourceId is { } id && included.Contains(id) ? id
                    : candidates.FirstOrDefault(c => c.Key == definition.Key && c.Value == savedValue && included.Contains(c.SourceId))?.SourceId;
                options.Add(new FactOptionDto(savedValue, "saved", sourceId, sourceId is { } sid ? titles[sid] : null));
            }
            if (catalogValue is not null && catalogValue != savedValue)
            {
                options.Add(new FactOptionDto(catalogValue, "catalog", null, null));
            }
            foreach (var c in candidates.Where(c => c.Key == definition.Key && sources.Any(s => s.Id == c.SourceId && s.Included)))
            {
                if (options.All(o => o.Value != c.Value))
                {
                    options.Add(new FactOptionDto(c.Value, "source", c.SourceId, titles[c.SourceId]));
                }
            }
            return new FactDto(definition.Key, definition.Label, definition.Kind, definition.CatalogField, savedValue, catalogValue, options);
        }).ToList();

        return new WorkspaceDto(show.Id, show.Title, dossier?.GatheredAtUtc, dossier?.Draft, dossier?.DraftingSinceUtc, dossier?.DraftProblem,
            sources.OrderBy(s => numbers.GetValueOrDefault(s.Id, int.MaxValue)).ThenBy(s => s.RetrievedAtUtc)
                .Select(s => new SourceDto(s.Id, numbers.TryGetValue(s.Id, out var n) ? n : null, s.Kind, s.Url, s.Title, s.Excerpt, s.Included, s.RetrievedAtUtc))
                .ToList(),
            facts, saved is null ? null : ToDto(saved), versions, notes, drafter.Model, tmdb.Configured,
            dossier is not null && ResearchAssistant.PreparedLast(dossier) ? dossier.AssistantPreparedAtUtc : null, dossier?.AssistantReason);
    }

    /// <summary>
    /// Included sources numbered as drafts and saves cite them: Wikidata, Wikipedia, TMDB, then pages by when added.
    /// </summary>
    internal static List<(int Number, ResearchSource Source)> Number(IEnumerable<ResearchSource> sources) =>
        sources.Where(s => s.Included)
            .OrderBy(s => Array.IndexOf(KindOrder, s.Kind)).ThenBy(s => s.RetrievedAtUtc)
            .Select((s, i) => (i + 1, s))
            .ToList();

    /// <param name="touch">Stamp the workspace as changed now (a moderator's change); a new one made without it reads as
    /// never changed (<see cref="DateTime.UnixEpoch"/>), so the assistant can try it again.</param>
    internal static async Task<Dossier> EnsureDossierAsync(ResearchContext db, CatalogShow show, DateTime now, CancellationToken ct, bool touch = true)
    {
        var dossier = await db.Dossiers.FindAsync([show.Id], ct);
        if (dossier is null)
        {
            dossier = new Dossier { ShowId = show.Id, ShowTitle = show.Title, UpdatedAtUtc = DateTime.UnixEpoch };
            db.Dossiers.Add(dossier);
        }
        dossier.ShowTitle = show.Title;
        if (touch)
        {
            dossier.UpdatedAtUtc = now;
        }
        return dossier;
    }

    private static async Task TouchAsync(ResearchContext db, Guid showId, TimeProvider time, CancellationToken ct)
    {
        if (await db.Dossiers.FindAsync([showId], ct) is { } dossier)
        {
            dossier.UpdatedAtUtc = time.GetUtcNow().UtcDateTime;
        }
    }

    private static Task<SavedResearch?> LatestAsync(ResearchContext db, Guid showId, CancellationToken ct) =>
        db.Saved.AsNoTracking().Where(s => s.ShowId == showId).OrderByDescending(s => s.Version).FirstOrDefaultAsync(ct);

    private static SavedResearchDto ToDto(SavedResearch saved)
    {
        var sources = JsonSerializer.Deserialize<List<SavedSource>>(saved.Sources, Json) ?? [];
        var facts = (JsonSerializer.Deserialize<List<SavedFact>>(saved.Facts, Json) ?? [])
            .Where(f => ResearchFacts.ByKey.ContainsKey(f.Key))
            .Select(f => new SavedFactDto(f.Key, ResearchFacts.ByKey[f.Key].Label, ResearchFacts.ByKey[f.Key].Kind, f.Value,
                sources.FirstOrDefault(s => s.Id == f.SourceId)?.Number))
            .ToList();
        return new SavedResearchDto(saved.ShowId, saved.Version, saved.Insight, facts, sources, saved.SavedAtUtc, saved.SavedByName);
    }
}
