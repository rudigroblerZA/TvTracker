using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Analytics.API.Services;
using Analytics.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using TvTracker;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Analytics.API.Apis;

public static partial class TasteMatchApi
{
    /// <summary>
    /// The result for a match and the friend's side, or why there is none: the catalog couldn't be asked (try again),
    /// or it can't compare the two yet (a show with no vector leaves a side with too few), told as <paramref name="tooFew"/>.
    /// </summary>
    private static async Task<(TasteMatchDto? Result, ProblemHttpResult? Refusal)> ResultAsync(AnalyticsContext db, CatalogMatchClient catalog,
        TasteMatchRow match, IReadOnlyDictionary<Guid, double> friend, HashSet<Guid> friendKnown, string tooFew, ILoggerFactory loggers,
        CancellationToken ct)
    {
        var (inviterKnown, inviterLoved) = await ReunionsApi.LoveAsync(db, match.InviterUserId, ct);
        var inviter = TasteMatch.Side(inviterLoved);

        CatalogComparison compared;
        try
        {
            compared = await catalog.CompareAsync(inviter, friend, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            CatalogCompareFailed(loggers.CreateLogger(LogCategory), ex);
            return (null, TryAgain());
        }
        if (compared.Alike is not { } alike)
        {
            return (null, Problem("pick-another", tooFew));
        }

        // What either already knows is no suggestion: the catalog was told only what they love.
        var together = compared.Together.Where(id => !inviterKnown.Contains(id) && !friendKnown.Contains(id)).ToList();
        var ids = inviter.Keys.Concat(friend.Keys).Concat(together).Distinct().ToList();
        var shows = await db.Shows.AsNoTracking().Where(s => ids.Contains(s.ShowId))
            .Select(s => new { s.ShowId, s.Title, s.PosterUrl, s.Genres })
            .ToDictionaryAsync(s => s.ShowId, s => new MatchShow(s.Title, s.PosterUrl, s.Genres), ct);
        return (TasteMatch.Of(match.Token, inviter, friend, match.InviterUnnamed.Concat(match.FriendUnnamed).ToHashSet(), alike,
            compared.SeedsFirst, compared.SeedsSecond, together, compared.Loose, shows), null);
    }

    /// <summary>
    /// Makes the match done, and stores the news for the inviter with it: saved together, sent by the worker's outbox.
    /// False, with nothing saved, when someone else changed the match first (two answers at once): the caller then
    /// treats the link as gone.
    /// </summary>
    private static async Task<bool> FinishAsync(AnalyticsContext db, TasteMatchRow match, TasteMatchDto result, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        match.Result = JsonSerializer.Serialize(result, Json);
        match.DoneAtUtc = now;
        match.ExpiresAtUtc = now + TasteMatchRow.KeptFor;
        db.IntegrationEventLogs.Add(IntegrationEventLogEntry.For(
            new TasteMatchAnsweredIntegrationEvent(match.InviterUserId, match.Token, match.FriendDisplayName, result.Score), time));
        return await SaveIfUnchangedAsync(db, ct);
    }

    /// <summary>
    /// Whether there is a block between a signed-in caller and either of the match's two people (other than themselves):
    /// so the inviter is checked against a member friend as the friend is against the inviter. Clear for a guest.
    /// Unknown when Social couldn't be asked: the caller decides what may still go ahead.
    /// </summary>
    private static async Task<Blocks> BlocksAsync(SocialBlocksClient blocks, TasteMatchRow match, string? userId, ILoggerFactory loggers, CancellationToken ct)
    {
        if (userId is null)
        {
            return Blocks.Clear;
        }
        try
        {
            var others = new[] { match.InviterUserId, match.FriendUserId }.OfType<string>().Where(id => id != userId);
            var answers = await Task.WhenAll(others.Select(other => blocks.BlockedBetweenAsync(other, userId, ct)));
            return answers.Contains(true) ? Blocks.Blocked : Blocks.Clear;
        }
        // Anything but the caller going away: Social down or slow, its circuit open, the service token refused.
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            BlocksLookupFailed(loggers.CreateLogger(LogCategory), ex);
            return Blocks.Unknown;
        }
    }

    /// <summary>
    /// Saves, unless someone else changed the match first (two answers at once): then nothing is saved, and the caller
    /// treats the link as gone.
    /// </summary>
    private static async Task<bool> SaveIfUnchangedAsync(AnalyticsContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
    }

    private static ProblemHttpResult TryAgain() =>
        TypedResults.Problem("Couldn't check that just now. Try again in a moment.", statusCode: StatusCodes.Status503ServiceUnavailable, title: "Try again");

    private static bool SameKey(string expected, string given) =>
        CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(expected), System.Text.Encoding.UTF8.GetBytes(given));

    private static Task<List<MatchShowDto>> NameableAsync(AnalyticsContext db, IReadOnlyDictionary<Guid, double> side, CancellationToken ct) =>
        ShowsAsync(db, TasteMatch.Nameable(side), ct);

    /// <summary>
    /// These shows by name, in the order given; one that's gone from the catalog is left out.
    /// </summary>
    private static async Task<List<MatchShowDto>> ShowsAsync(AnalyticsContext db, IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        var shows = await db.Shows.AsNoTracking().Where(s => ids.Contains(s.ShowId))
            .Select(s => new { s.ShowId, s.Title, s.PosterUrl }).ToDictionaryAsync(s => s.ShowId, ct);
        return ids.Where(shows.ContainsKey).Select(id => new MatchShowDto(id, shows[id].Title, shows[id].PosterUrl)).ToList();
    }

    /// <summary>
    /// The match with this token, unless it has expired.
    /// </summary>
    private static async Task<TasteMatchRow?> FindAsync(AnalyticsContext db, string token, TimeProvider time, CancellationToken ct, bool tracked = false)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var matches = tracked ? db.TasteMatches : db.TasteMatches.AsNoTracking();
        return await matches.SingleOrDefaultAsync(m => m.Token == token && m.ExpiresAtUtc >= now, ct);
    }

    /// <param name="tellOther">Whether each of two members may be told who the other is: only once it's known there is no
    /// block between them.</param>
    private static MatchViewDto View(TasteMatchRow match, ClaimsPrincipal user, IReadOnlyList<MatchShowDto>? nameable = null, bool tellOther = false)
    {
        var userId = UserIdOf(user);
        var you = userId is null ? null : userId == match.InviterUserId ? "inviter" : userId == match.FriendUserId ? "friend" : null;
        // Each of two members is told who the other is; nobody else is, and a guest has no id to tell.
        var other = you switch { "inviter" => match.FriendUserId, "friend" => match.InviterUserId, _ => null };
        return new MatchViewDto(match.Token, StateOf(match), match.InviterDisplayName, match.FriendDisplayName, you, ResultOf(match), nameable,
            OtherUserId: match.Result is null || !tellOther ? null : other);
    }

    private static string StateOf(TasteMatchRow match) => match.Result is null ? "open" : "done";

    internal static TasteMatchDto? ResultOf(TasteMatchRow match) =>
        match.Result is null ? null : JsonSerializer.Deserialize<TasteMatchDto>(match.Result, Json);

    /// <summary>
    /// The caller's id when they're signed in as a person; null for a guest.
    /// </summary>
    private static string? UserIdOf(ClaimsPrincipal user) => user.Identity?.IsAuthenticated == true ? user.FindFirstValue("sub") : null;

    /// <summary>
    /// A first name fit to show to whoever has the link: the first word, without control characters, cut to
    /// <see cref="MaxNameLength"/>; null when nothing is left.
    /// </summary>
    internal static string? FirstName(string? name)
    {
        var first = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return string.IsNullOrEmpty(first) ? null : first.Length > MaxNameLength ? first[..MaxNameLength] : first;
    }

    private static string NewToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    private static ProblemHttpResult Problem(string code, string detail) =>
        TypedResults.Problem(detail, statusCode: StatusCodes.Status409Conflict, title: "Not yet", extensions: new Dictionary<string, object?> { ["code"] = code });

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't ask the catalog to compare two tastes for a match")]
    private static partial void CatalogCompareFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't ask Social about blocks for a taste match")]
    private static partial void BlocksLookupFailed(ILogger logger, Exception exception);
}
