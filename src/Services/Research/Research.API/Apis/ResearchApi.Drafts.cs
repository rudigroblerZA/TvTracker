using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Research.API.Services;
using Research.Data;

namespace Research.API.Apis;

// Draft: asking the model for an insight, and keeping the moderator's edits to it.
public static partial class ResearchApi
{
    /// <summary>
    /// Starts a draft in the background; 202, and the workspace says it's drafting until it's done.
    /// </summary>
    private static async Task<Results<Accepted, NotFound, ValidationProblem>> DraftAsync(
        Guid showId, ClaimsPrincipal user, Researchers researchers, ResearchContext db, DraftQueue drafts, TimeProvider time, CancellationToken ct)
    {
        if (!researchers.Allowed(user) || await db.Dossiers.FindAsync([showId], ct) is not { } dossier)
        {
            return TypedResults.NotFound();
        }

        var now = time.GetUtcNow().UtcDateTime;
        if (dossier.DraftingSinceUtc is { } since && now - since < DraftQueue.Stale)
        {
            return TypedResults.Accepted((string?)null);
        }
        var numbered = Number(await db.Sources.AsNoTracking().Where(s => s.ShowId == showId).ToListAsync(ct));
        if (numbered.Count == 0)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["sources"] = ["Include at least one source to draft from."] });
        }

        dossier.DraftingSinceUtc = now;
        dossier.DraftProblem = null;
        dossier.UpdatedAtUtc = now;
        await db.SaveChangesAsync(ct);
        drafts.Enqueue(showId, dossier.ShowTitle, numbered);
        return TypedResults.Accepted((string?)null);
    }

    /// <summary>
    /// Keeps the moderator's edits to the draft between sessions.
    /// </summary>
    private static async Task<Results<NoContent, NotFound>> KeepDraftAsync(
        Guid showId, DraftRequest request, ClaimsPrincipal user, Researchers researchers, ResearchContext db, TimeProvider time, CancellationToken ct)
    {
        if (!researchers.Allowed(user) || await db.Dossiers.FindAsync([showId], ct) is not { } dossier)
        {
            return TypedResults.NotFound();
        }
        dossier.Draft = request.Text is { Length: > 0 } text ? Text.Clip(text, 8000) : null;
        dossier.UpdatedAtUtc = time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }
}
