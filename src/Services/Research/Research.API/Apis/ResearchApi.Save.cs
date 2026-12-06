using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Research.API.Services;
using Research.Data;

namespace Research.API.Apis;

// Save: a new version of the trusted record, with its catalog fields applied first.
public static partial class ResearchApi
{
    private static async Task<Results<Ok<SaveResultDto>, NotFound, ValidationProblem, ProblemHttpResult>> SaveAsync(
        Guid showId, SaveRequest request, ClaimsPrincipal user, Researchers researchers, ResearchContext db, CatalogReader catalog,
        CatalogOverrides overrides, TimeProvider time, CancellationToken ct)
    {
        if (!researchers.Allowed(user) || await catalog.GetShowAsync(showId, ct) is not { } show)
        {
            return TypedResults.NotFound();
        }

        var sources = Number(await db.Sources.AsNoTracking().Where(s => s.ShowId == showId).ToListAsync(ct));
        var insight = (request.Insight ?? "").Trim();
        var facts = (request.Facts ?? []).Select(f => f with { Value = (f.Value ?? "").Trim() }).Where(f => f.Value.Length > 0).ToList();
        var errors = new Dictionary<string, string[]>();
        if (insight.Length is 0 or > 4000)
        {
            errors["insight"] = ["The insight is 1 to 4000 characters."];
        }
        else if (Citations().Matches(insight).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).FirstOrDefault(n => n < 1 || n > sources.Count) is > 0 and var bad)
        {
            errors["insight"] = [$"The insight cites [{bad}], but {sources.Count} sources are included."];
        }
        foreach (var group in facts.GroupBy(f => f.Key).Where(g => g.Count() > 1))
        {
            errors[group.Key] = ["Give each fact once."];
        }
        foreach (var fact in facts)
        {
            if (ResearchFacts.Validate(fact.Key, fact.Value) is { } problem)
            {
                errors[fact.Key] = [problem];
            }
            else if (fact.SourceId is { } id && sources.All(s => s.Source.Id != id))
            {
                errors[fact.Key] = ["That source isn't included."];
            }
        }
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        // Catalog fields first: the record is saved only once the catalog holds the same values.
        var previous = await LatestAsync(db, showId, ct);
        var previousFacts = previous is null ? [] : JsonSerializer.Deserialize<List<SavedFact>>(previous.Facts, Json) ?? [];
        var outcomes = new List<CatalogFieldOutcome>();
        foreach (var definition in ResearchFacts.All.Where(f => f.CatalogField is not null))
        {
            var fact = facts.FirstOrDefault(f => f.Key == definition.Key);
            if (fact is not null)
            {
                var (outcome, detail) = await overrides.ApplyAsync(showId, definition.CatalogField!, fact.Value, ct);
                if (outcome != OverrideOutcome.Applied)
                {
                    return CatalogProblem(definition, outcome, detail);
                }
                outcomes.Add(new CatalogFieldOutcome(definition.Key, definition.CatalogField!, "applied"));
            }
            else if (previousFacts.Any(f => f.Key == definition.Key))
            {
                if (await overrides.RemoveAsync(showId, definition.CatalogField!, ct) != OverrideOutcome.Removed)
                {
                    return CatalogProblem(definition, OverrideOutcome.Unavailable, null);
                }
                outcomes.Add(new CatalogFieldOutcome(definition.Key, definition.CatalogField!, "removed"));
            }
        }

        var now = time.GetUtcNow().UtcDateTime;
        var dossier = await EnsureDossierAsync(db, show, now, ct);
        dossier.Draft = insight;
        var saved = new SavedResearch
        {
            Id = Guid.CreateVersion7(),
            ShowId = showId,
            Version = (previous?.Version ?? 0) + 1,
            Insight = insight,
            Facts = JsonSerializer.Serialize(facts.OrderBy(f => ResearchFacts.All.ToList().FindIndex(d => d.Key == f.Key)), Json),
            Sources = JsonSerializer.Serialize(sources.Select(s => new SavedSource(s.Number, s.Source.Id, s.Source.Kind, s.Source.Title, s.Source.Url, s.Source.RetrievedAtUtc)), Json),
            SavedAtUtc = now,
            SeasonsAtSave = RefreshReasons.Seasons(show),
            SavedById = user.FindFirstValue("sub"),
            SavedByName = user.FindFirstValue("name") ?? user.FindFirstValue("preferred_username") ?? "a moderator"
        };
        db.Saved.Add(saved);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(new SaveResultDto(ToDto(saved), outcomes));
    }

    private static ProblemHttpResult CatalogProblem(FactDefinition fact, OverrideOutcome outcome, string? detail) => TypedResults.Problem(
        outcome switch
        {
            OverrideOutcome.Invalid => $"The catalog refused the {fact.Label.ToLowerInvariant()}: {detail}. Nothing was saved.",
            OverrideOutcome.NotInCatalog => "The show is no longer in the catalog. Nothing was saved.",
            _ => "The catalog sync worker didn't answer, so its fields couldn't be applied. Nothing was saved; try again."
        },
        statusCode: outcome == OverrideOutcome.Invalid ? StatusCodes.Status400BadRequest : StatusCodes.Status503ServiceUnavailable);

    [GeneratedRegex(@"\[(\d{1,3})\]")]
    private static partial Regex Citations();
}
