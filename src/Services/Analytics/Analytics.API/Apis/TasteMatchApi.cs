using System.Security.Claims;
using System.Text.Json;
using Analytics.API.Services;
using Analytics.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TvTracker;

namespace Analytics.API.Apis;

/// <summary>
/// Taste Match: a member starts a match and sends its link; a friend answers, signed in or not; both see the result.
/// This only stores matches and loads each side; the score and what a result may name are the engine's
/// (<see cref="TasteMatch"/>), and the comparison by meaning is the catalog's (<see cref="CatalogMatchClient"/>).
/// <list type="bullet">
/// <item><b>The link is the key.</b> Opening a match and answering it as a guest need no sign-in; they are rate limited
/// by address, as shared lists' links are. An unknown, expired or deleted token all read the same: 404.</item>
/// <item><b>One answer.</b> The first answer makes the match done; the result is stored and never recomputed. Two
/// answers at once can't both win: the row carries a version, and the one saved second finds the link gone.</item>
/// <item><b>Blocks:</b> a signed-in caller can't open, answer or claim a match when there is a block between them and
/// either of its two people; it reads as gone, to the inviter too once the friend has blocked them. Social knows who
/// has blocked whom (<see cref="SocialBlocksClient"/>). When Social can't be asked, a match can still be read (without
/// telling either who the other is), but not answered or claimed: that is tried again. A signed-out guest is nobody
/// to block.</item>
/// <item><b>The inviter is told</b> when the friend answers: an event stored with the result, which the worker's outbox
/// sends and Notifications turns into an inbox item.</item>
/// <item><b>Sides aren't stored</b> for members: they are read when the friend answers.</item>
/// <item><b>The card</b> is the result as a picture (<see cref="MatchCard"/>): drawn on first request and kept in memory
/// for an hour (a result never changes, but a card is asked for in a burst and then hardly again). It is only served while its match exists.</item>
/// <item><b>Expiry:</b> an open link after 30 days, a done match after a year. Expired matches read as gone at once and
/// are deleted the next time anyone starts a match.</item>
/// </list>
/// </summary>
public static partial class TasteMatchApi
{
    /// <summary>
    /// The most links a member may have waiting for a friend.
    /// </summary>
    private const int MaxOpen = 20;

    private const int MaxNameLength = 30;

    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    private const string LogCategory = "Analytics.API.TasteMatch";

    /// <summary>
    /// What Social says of a caller and a match's two people.
    /// </summary>
    private enum Blocks
    {
        /// <summary>
        /// No block between them, or the caller is a guest.
        /// </summary>
        Clear,
        Blocked,

        /// <summary>
        /// Social couldn't be asked.
        /// </summary>
        Unknown
    }

    /// <summary>
    /// The calls that need a member; mapped inside the signed-in group.
    /// </summary>
    public static void MapTasteMatchApi(this RouteGroupBuilder api)
    {
        api.MapPost("/me/matches", StartAsync).RequireFeature(FeatureFlags.TasteMatch);
        api.MapGet("/me/matches", MineAsync).RequireFeature(FeatureFlags.TasteMatch);
        api.MapPut("/me/matches/{token}/unnamed", SetUnnamedAsync).RequireFeature(FeatureFlags.TasteMatch);
        api.MapPost("/matches/{token}/accept", AcceptAsync).RequireFeature(FeatureFlags.TasteMatch);
        api.MapPost("/matches/{token}/claim", ClaimAsync).RequireFeature(FeatureFlags.TasteMatch);
    }

    /// <summary>
    /// The calls anyone with the link may make.
    /// </summary>
    public static void MapTasteMatchLinkApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1/matches").AllowAnonymous().RequireRateLimiting(ClientRateLimiting.LinkedList).RequireFeature(FeatureFlags.TasteMatch);
        api.MapGet("/{token}", OpenAsync);
        api.MapPost("/{token}/picks", PickAsync);
        api.MapDelete("/{token}", DeleteAsync);
        api.MapGet("/{token}/card.png", CardAsync);
    }

    internal static async Task<Results<Ok<MatchStartedDto>, ProblemHttpResult>> StartAsync(
        ClaimsPrincipal user, AnalyticsContext db, MatchMetrics metrics, TimeProvider time, CancellationToken ct)
    {
        var userId = user.GetUserId();
        var now = time.GetUtcNow().UtcDateTime;
        // The sweep: nothing else deletes an expired match, and a match can only be started here.
        await db.TasteMatches.Where(m => m.ExpiresAtUtc < now).ExecuteDeleteAsync(ct);

        var side = TasteMatch.Side((await ReunionsApi.LoveAsync(db, userId, ct)).Loved);
        if (side.Count < TasteMatch.MinLoved)
        {
            return Problem("too-few-shows", $"Rate or follow {TasteMatch.MinLoved - side.Count} more {(TasteMatch.MinLoved - side.Count == 1 ? "show" : "shows")} first: a match needs {TasteMatch.MinLoved} you love.");
        }
        if (await db.TasteMatches.CountAsync(m => m.InviterUserId == userId && m.Result == null, ct) >= MaxOpen)
        {
            return Problem("too-many-open", $"You have {MaxOpen} matches waiting for a friend. Cancel one to start another.");
        }

        var match = new TasteMatchRow
        {
            Token = NewToken(),
            InviterUserId = userId,
            InviterDisplayName = FirstName(user.GetDisplayName()),
            CreatedAtUtc = now,
            ExpiresAtUtc = now + TasteMatchRow.OpenFor
        };
        db.TasteMatches.Add(match);
        await db.SaveChangesAsync(ct);
        metrics.Started();
        return TypedResults.Ok(new MatchStartedDto(match.Token, await NameableAsync(db, side, ct)));
    }

    internal static async Task<Ok<List<MyMatchDto>>> MineAsync(ClaimsPrincipal user, AnalyticsContext db, TimeProvider time, CancellationToken ct)
    {
        var userId = user.GetUserId();
        var now = time.GetUtcNow().UtcDateTime;
        var matches = await db.TasteMatches.AsNoTracking()
            .Where(m => (m.InviterUserId == userId || m.FriendUserId == userId) && m.ExpiresAtUtc >= now)
            .OrderByDescending(m => m.CreatedAtUtc)
            .ToListAsync(ct);
        return TypedResults.Ok(matches.Select(m =>
        {
            var inviter = m.InviterUserId == userId;
            return new MyMatchDto(m.Token, StateOf(m), inviter ? "inviter" : "friend", inviter ? m.FriendDisplayName : m.InviterDisplayName,
                ResultOf(m)?.Score, m.CreatedAtUtc, m.DoneAtUtc);
        }).ToList());
    }

    /// <summary>
    /// The inviter's shows not to name, while the match is still open.
    /// </summary>
    internal static async Task<Results<NoContent, NotFound>> SetUnnamedAsync(
        string token, MatchUnnamedRequest request, ClaimsPrincipal user, AnalyticsContext db, TimeProvider time, CancellationToken ct)
    {
        var userId = user.GetUserId();
        if (await FindAsync(db, token, time, ct, tracked: true) is not { Result: null } match || match.InviterUserId != userId)
        {
            return TypedResults.NotFound();
        }

        match.InviterUnnamed = request.Unnamed.Distinct().Take(TasteMatch.MaxScored).ToList();
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    internal static async Task<Results<Ok<MatchViewDto>, NotFound>> OpenAsync(
        string token, ClaimsPrincipal user, AnalyticsContext db, SocialBlocksClient blocks, ILoggerFactory loggers, TimeProvider time,
        CancellationToken ct)
    {
        if (await FindAsync(db, token, time, ct) is not { } match)
        {
            return TypedResults.NotFound();
        }
        // Reading goes ahead when Social can't say; the view then tells neither of the two who the other is.
        var between = await BlocksAsync(blocks, match, UserIdOf(user), loggers, ct);
        if (between == Blocks.Blocked)
        {
            return TypedResults.NotFound();
        }

        // A signed-in friend sees what of theirs could be named before they answer.
        IReadOnlyList<MatchShowDto>? nameable = null;
        if (match.Result is null && UserIdOf(user) is { } userId && userId != match.InviterUserId)
        {
            nameable = await NameableAsync(db, TasteMatch.Side((await ReunionsApi.LoveAsync(db, userId, ct)).Loved), ct);
        }
        return TypedResults.Ok(View(match, user, nameable, tellOther: between == Blocks.Clear));
    }

    /// <summary>
    /// A guest's answer: the shows they picked, and a first name if they gave one.
    /// </summary>
    internal static async Task<Results<Ok<MatchViewDto>, NotFound, ProblemHttpResult>> PickAsync(
        string token, MatchPicksRequest request, ClaimsPrincipal user, AnalyticsContext db, CatalogMatchClient catalog, SocialBlocksClient blocks,
        MatchMetrics metrics, ILoggerFactory loggers, TimeProvider time, CancellationToken ct)
    {
        if (await FindAsync(db, token, time, ct, tracked: true) is not { Result: null } match)
        {
            return TypedResults.NotFound();
        }
        // Picking shows instead of using one's own doesn't get a signed-in member round a block.
        switch (await BlocksAsync(blocks, match, UserIdOf(user), loggers, ct))
        {
            case Blocks.Blocked: return TypedResults.NotFound();
            case Blocks.Unknown: return TryAgain();
        }

        var asked = request.ShowIds.Distinct().Take(TasteMatch.MaxPicks).ToList();
        // The ones that are shows, in the order they were picked.
        var known = await db.Shows.AsNoTracking().Where(s => asked.Contains(s.ShowId)).Select(s => s.ShowId).ToHashSetAsync(ct);
        var picks = asked.Where(known.Contains).ToList();
        if (picks.Count < TasteMatch.MinPicks)
        {
            return Problem("too-few-picks", $"Pick at least {TasteMatch.MinPicks} shows.");
        }

        var side = TasteMatch.Picked(picks);
        var (result, refusal) = await ResultAsync(db, catalog, match, side, picks.ToHashSet(),
            "One of those is too new to compare yet. Pick one more show.", loggers, ct);
        if (result is null)
        {
            return refusal!;
        }

        match.GuestPicks = picks;
        match.GuestKey = NewToken();
        match.FriendDisplayName = FirstName(request.Name);
        if (!await FinishAsync(db, match, result, time, ct))
        {
            return TypedResults.NotFound();
        }
        metrics.Answered(guest: true);
        return TypedResults.Ok(View(match, user) with { GuestKey = match.GuestKey });
    }

    /// <summary>
    /// A member friend's answer: their own shows, less the ones they asked not to have named.
    /// </summary>
    internal static async Task<Results<Ok<MatchViewDto>, NotFound, ProblemHttpResult>> AcceptAsync(
        string token, MatchUnnamedRequest? request, ClaimsPrincipal user, AnalyticsContext db, CatalogMatchClient catalog, SocialBlocksClient blocks,
        MatchMetrics metrics, ILoggerFactory loggers, TimeProvider time, CancellationToken ct)
    {
        var userId = user.GetUserId();
        if (await FindAsync(db, token, time, ct, tracked: true) is not { Result: null } match)
        {
            return TypedResults.NotFound();
        }
        switch (await BlocksAsync(blocks, match, userId, loggers, ct))
        {
            case Blocks.Blocked: return TypedResults.NotFound();
            case Blocks.Unknown: return TryAgain();
        }
        if (match.InviterUserId == userId)
        {
            return Problem("own-match", "This is your own match: send the link to a friend.");
        }

        var (known, loved) = await ReunionsApi.LoveAsync(db, userId, ct);
        var side = TasteMatch.Side(loved);
        if (side.Count < TasteMatch.MinPicks)
        {
            return Problem("too-few-shows", $"Rate or follow a few shows first, or sign out and pick {TasteMatch.MinPicks} for this match.");
        }

        match.FriendUnnamed = (request?.Unnamed ?? []).Distinct().Take(TasteMatch.MaxScored).ToList();
        var (result, refusal) = await ResultAsync(db, catalog, match, side, known,
            "Too few of your shows can be compared yet. Try again in a few minutes.", loggers, ct);
        if (result is null)
        {
            return refusal!;
        }

        match.FriendUserId = userId;
        match.FriendDisplayName = FirstName(user.GetDisplayName());
        if (!await FinishAsync(db, match, result, time, ct))
        {
            return TypedResults.NotFound();
        }
        metrics.Answered(guest: false);
        return TypedResults.Ok(View(match, user, tellOther: true));
    }

    /// <summary>
    /// A guest who answered and then made an account attaches the match to it: they become its friend, as if they had
    /// answered signed in, and are handed their picks to follow if they wish. Needs the key they were given when they
    /// answered. Nothing else is carried over: the picks stay picks until they follow them.
    /// </summary>
    internal static async Task<Results<Ok<MatchClaimedDto>, NotFound, ProblemHttpResult>> ClaimAsync(
        string token, [FromQuery] string key, ClaimsPrincipal user, AnalyticsContext db, SocialBlocksClient blocks, MatchMetrics metrics,
        ILoggerFactory loggers, TimeProvider time, CancellationToken ct)
    {
        var userId = user.GetUserId();
        if (await FindAsync(db, token, time, ct, tracked: true) is not { Result: not null, FriendUserId: null, GuestKey: { } guestKey } match
            || !SameKey(guestKey, key) || match.InviterUserId == userId)
        {
            return TypedResults.NotFound();
        }
        switch (await BlocksAsync(blocks, match, userId, loggers, ct))
        {
            case Blocks.Blocked: return TypedResults.NotFound();
            case Blocks.Unknown: return TryAgain();
        }

        match.FriendUserId = userId;
        // The device that answered is now signed in: the key has done its work.
        match.GuestKey = null;
        if (!await SaveIfUnchangedAsync(db, ct))
        {
            return TypedResults.NotFound();
        }
        metrics.Claimed();

        return TypedResults.Ok(new MatchClaimedDto(View(match, user, tellOther: true), await ShowsAsync(db, match.GuestPicks, ct)));
    }

    /// <summary>
    /// Deletes a match: the inviter, the friend when signed in, or the guest from the device that answered.
    /// </summary>
    internal static async Task<Results<NoContent, NotFound>> DeleteAsync(
        string token, ClaimsPrincipal user, AnalyticsContext db, TimeProvider time, [FromQuery] string? key = null, CancellationToken ct = default)
    {
        if (await FindAsync(db, token, time, ct, tracked: true) is not { } match)
        {
            return TypedResults.NotFound();
        }

        var userId = UserIdOf(user);
        var allowed = (userId is not null && (userId == match.InviterUserId || userId == match.FriendUserId))
            || (match.GuestKey is { } guestKey && key is not null && SameKey(guestKey, key));
        if (!allowed)
        {
            // The same answer as an unknown token: who may delete says nothing about whether a match exists.
            return TypedResults.NotFound();
        }

        db.TasteMatches.Remove(match);
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    // Not for long: a card is asked for in a burst (the page, a pasted link's preview) and then hardly again, and each
    // is up to a megabyte held in this process.
    private static readonly TimeSpan CardKeptFor = TimeSpan.FromHours(1);

    /// <summary>
    /// The largest poster read for a card.
    /// </summary>
    private const int MaxPosterBytes = 4 * 1024 * 1024;

    public const string PosterClient = "match-posters";
}
