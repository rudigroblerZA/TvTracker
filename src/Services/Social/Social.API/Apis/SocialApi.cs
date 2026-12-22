using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Social.Data;
using TvTracker;

namespace Social.API.Apis;

/// <summary>
/// People following people: the feed, people pages, search, follow requests, blocks and shared lists. Who sees what is
/// decided by <see cref="Visibility"/>.
/// <list type="bullet">
/// <item><b>Here:</b> the routes, the caller's own settings and export, and what the rest share (people with their
/// counts, feed items, the caller's profile).</item>
/// <item><b>SocialApi.People.cs:</b> the feed, search, a person's page and a shared list.</item>
/// <item><b>SocialApi.Follows.cs:</b> following and requests, blocks, followers and following.</item>
/// </list>
/// </summary>
public static partial class SocialApi
{
    public const int FeedPage = 30;
    private const int SearchLimit = 20;
    private const int PersonActivity = 20;

    public static RouteGroupBuilder MapSocialApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1").RequireAuthorization().RequireFeature(FeatureFlags.Social);

        api.MapGet("/me/social", GetMeAsync);
        api.MapPut("/me/social/settings", UpdateSettingsAsync);
        api.MapGet("/me/follow-requests", GetRequestsAsync);
        api.MapPost("/me/follow-requests/{userId}/approve", ApproveAsync);
        api.MapDelete("/me/follow-requests/{userId}", DeclineAsync);
        api.MapGet("/me/blocks", GetBlocksAsync);
        api.MapGet("/feed", GetFeedAsync);
        api.MapGet("/people", SearchAsync).RequireRateLimiting(ClientRateLimiting.PeopleSearch);
        api.MapGet("/people/{userId}", GetPersonAsync);
        api.MapPost("/people/{userId}/follow", FollowAsync);
        api.MapDelete("/people/{userId}/follow", UnfollowAsync);
        api.MapPost("/people/{userId}/block", BlockAsync);
        api.MapDelete("/people/{userId}/block", UnblockAsync);
        api.MapGet("/people/{userId}/followers", GetFollowersAsync);
        api.MapGet("/people/{userId}/following", GetFollowingAsync);
        api.MapGet("/people/{userId}/lists/{listId:guid}", GetListAsync);

        app.MapExportApi();

        return api;
    }

    /// <summary>
    /// The data export works whether or not the feature is on: it's the user's data either way.
    /// </summary>
    public static void MapExportApi(this IEndpointRouteBuilder app) =>
        app.MapGroup("/api/v1").RequireAuthorization().MapGet("/me/export", ExportAsync);

    private static async Task<Ok<MySocialDto>> GetMeAsync(ClaimsPrincipal user, SocialContext db, TimeProvider time, Branding brand, CancellationToken ct)
    {
        var me = await EnsureProfileAsync(user, db, time, brand, ct);
        return TypedResults.Ok(new MySocialDto(me.UserId, me.DisplayName, me.ShareActivity,
            await db.Follows.CountAsync(f => f.FolloweeId == me.UserId && f.Approved, ct),
            await db.Follows.CountAsync(f => f.FollowerId == me.UserId && f.Approved, ct),
            me.Private,
            await db.Follows.CountAsync(f => f.FolloweeId == me.UserId && !f.Approved, ct)));
    }

    /// <summary>
    /// Making a profile public approves every waiting request: nothing is left to approve.
    /// </summary>
    private static async Task<Ok<SocialSettings>> UpdateSettingsAsync(
        SocialSettings settings, ClaimsPrincipal user, SocialContext db, TimeProvider time, Branding brand, CancellationToken ct)
    {
        var me = await EnsureProfileAsync(user, db, time, brand, ct);
        me.ShareActivity = settings.ShareActivity ?? me.ShareActivity;
        if (settings.Private is { } isPrivate && isPrivate != me.Private)
        {
            me.Private = isPrivate;
            if (!isPrivate)
            {
                await db.Follows.Where(f => f.FolloweeId == me.UserId && !f.Approved)
                    .ExecuteUpdateAsync(f => f.SetProperty(x => x.Approved, true), ct);
            }
        }
        me.UpdatedAtUtc = time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(new SocialSettings(me.ShareActivity, me.Private));
    }

    /// <summary>
    /// For Identity's data export: the caller's settings, follows, requests, blocks and activity.
    /// </summary>
    internal static async Task<Ok<object>> ExportAsync(ClaimsPrincipal user, SocialContext db, CancellationToken ct)
    {
        var me = UserId(user);
        return TypedResults.Ok<object>(new
        {
            Profile = await db.Profiles.AsNoTracking().Where(p => p.UserId == me).Select(p => new { p.DisplayName, p.ShareActivity, p.Private }).SingleOrDefaultAsync(ct),
            Following = await db.Follows.AsNoTracking().Where(f => f.FollowerId == me).Select(f => new { f.FolloweeId, f.Approved, f.CreatedAtUtc }).ToListAsync(ct),
            Followers = await db.Follows.AsNoTracking().Where(f => f.FolloweeId == me).Select(f => new { f.FollowerId, f.Approved, f.CreatedAtUtc }).ToListAsync(ct),
            Blocked = await db.Blocks.AsNoTracking().Where(b => b.BlockerId == me).Select(b => new { b.BlockedId, b.CreatedAtUtc }).ToListAsync(ct),
            Activity = await db.Activities.AsNoTracking().Where(a => a.UserId == me).OrderBy(a => a.OccurredAtUtc)
                .Select(a => new { a.Kind, a.ShowId, a.EpisodeIds, a.Stars, a.OccurredAtUtc }).ToListAsync(ct),
            Groups = await db.GroupMembers.AsNoTracking().Where(m => m.UserId == me)
                .Select(m => new { m.GroupId, Name = db.Groups.Where(g => g.Id == m.GroupId).Select(g => g.Name).FirstOrDefault(), m.JoinedAtUtc }).ToListAsync(ct),
            Invites = await db.GroupInvites.AsNoTracking().Where(i => i.FromUserId == me).Select(i => new { i.GroupId, i.CreatedAtUtc, i.ExpiresAtUtc }).ToListAsync(ct),
            PickRoundsOpened = await db.PickRounds.AsNoTracking().Where(r => r.OpenedByUserId == me).Select(r => new { r.GroupId, r.OpenedAtUtc, r.ClosedAtUtc, r.WinnerShowId }).ToListAsync(ct),
            PickSuggestions = await db.PickSuggestions.AsNoTracking().Where(s => s.SuggestedByUserId == me).Select(s => new { s.RoundId, s.ShowId, s.SuggestedAtUtc }).ToListAsync(ct),
            PickVotes = await db.PickVotes.AsNoTracking().Where(v => v.UserId == me).Select(v => new { v.RoundId, v.ShowId, v.Value, v.VotedAtUtc }).ToListAsync(ct),
            PickPasses = await db.PickPasses.AsNoTracking().Where(p => p.UserId == me).Select(p => new { p.RoundId, p.PassedAtUtc }).ToListAsync(ct),
            LeaguesOpened = await db.PredictionLeagues.AsNoTracking().Where(l => l.OpenedByUserId == me).Select(l => new { l.GroupId, l.ShowId, l.EpisodeId, l.CreatedAtUtc }).ToListAsync(ct),
            LeaguesPlayed = await db.PredictionPlayers.AsNoTracking().Where(p => p.UserId == me).Select(p => new { p.LeagueId, p.JoinedAtUtc }).ToListAsync(ct),
            Predictions = await db.Predictions.AsNoTracking().Where(p => p.UserId == me).Select(p => new { p.LeagueId, p.QuestionId, p.Value, p.MadeAtUtc }).ToListAsync(ct),
            AnswerVotes = await db.AnswerVotes.AsNoTracking().Where(v => v.UserId == me).Select(v => new { v.LeagueId, v.QuestionId, v.Value, v.VotedAtUtc }).ToListAsync(ct),
            // How they asked to be told, their devices and their inbox: Notifications was a service of its own.
            Notifications = await Notifications.NotificationsApi.ExportAsync(me, db, ct)
        });
    }

    /// <summary>
    /// People in the order of <paramref name="ids"/>, with follow counts and how they relate to the caller.
    /// </summary>
    /// <param name="includeBlocked">Keep people blocked either way (the caller's own block list); others drop them.</param>
    internal static async Task<List<PersonDto>> PeopleAsync(SocialContext db, string me, List<string> ids, CancellationToken ct, bool includeBlocked = false)
    {
        var blocked = (await Visibility.BlockedWith(db, me).Where(id => ids.Contains(id)).ToListAsync(ct)).ToHashSet();
        var blockedByMe = (await db.Blocks.Where(b => b.BlockerId == me && ids.Contains(b.BlockedId)).Select(b => b.BlockedId).ToListAsync(ct)).ToHashSet();
        var profiles = await db.Profiles.AsNoTracking().Where(p => ids.Contains(p.UserId)).ToDictionaryAsync(p => p.UserId, ct);
        var approved = db.Follows.Where(f => f.Approved);
        var followers = await approved.Where(f => ids.Contains(f.FolloweeId)).GroupBy(f => f.FolloweeId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var following = await approved.Where(f => ids.Contains(f.FollowerId)).GroupBy(f => f.FollowerId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var mine = await db.Follows.Where(f => f.FollowerId == me && ids.Contains(f.FolloweeId)).ToDictionaryAsync(f => f.FolloweeId, f => f.Approved, ct);
        var followMe = (await approved.Where(f => f.FolloweeId == me && ids.Contains(f.FollowerId)).Select(f => f.FollowerId).ToListAsync(ct)).ToHashSet();

        return ids.Where(id => profiles.ContainsKey(id) && (includeBlocked || !blocked.Contains(id)))
            .Select(id => new PersonDto(id, profiles[id].DisplayName, followers.GetValueOrDefault(id), following.GetValueOrDefault(id),
                mine.TryGetValue(id, out var ok) && ok, followMe.Contains(id), id == me,
                profiles[id].Private, mine.TryGetValue(id, out var pending) && !pending, blockedByMe.Contains(id), profiles[id].Avatar))
            .ToList();
    }

    private static async Task<List<FeedItemDto>> ToDtosAsync(SocialContext db, List<Activity> items, CancellationToken ct)
    {
        var userIds = items.Select(a => a.UserId).Distinct().ToList();
        var showIds = items.Select(a => a.ShowId).Distinct().ToList();
        var episodeIds = items.SelectMany(a => a.EpisodeIds).Distinct().ToList();
        var people = await db.Profiles.AsNoTracking().Where(p => userIds.Contains(p.UserId))
            .ToDictionaryAsync(p => p.UserId, p => new { p.DisplayName, p.Avatar }, ct);
        var shows = await db.Shows.AsNoTracking().Where(s => showIds.Contains(s.ShowId)).ToDictionaryAsync(s => s.ShowId, ct);
        var episodes = await db.Episodes.AsNoTracking().Where(e => episodeIds.Contains(e.EpisodeId)).ToDictionaryAsync(e => e.EpisodeId, ct);

        return items.Select(a =>
            {
                var known = a.EpisodeIds.Where(episodes.ContainsKey).Select(id => episodes[id])
                    .OrderBy(e => e.SeasonNumber).ThenBy(e => e.EpisodeNumber).ToList();
                var show = shows.GetValueOrDefault(a.ShowId);
                var person = people.GetValueOrDefault(a.UserId);
                return new FeedItemDto(a.Id, a.UserId, person?.DisplayName ?? "Someone", a.Kind, a.ShowId, show?.Title, show?.PosterUrl,
                    a.EpisodeIds.Count,
                    known.Count > 0 ? new EpisodeCodeDto(known[0].SeasonNumber, known[0].EpisodeNumber) : null,
                    known.Count > 1 ? new EpisodeCodeDto(known[^1].SeasonNumber, known[^1].EpisodeNumber) : null,
                    a.Stars, a.OccurredAtUtc, person?.Avatar);
            })
            .ToList();
    }

    internal static string UserId(ClaimsPrincipal user) => user.GetUserId();

    /// <summary>
    /// The caller's profile. Identity sends names for everyone, but a caller can arrive here first; their token's name
    /// stands in until Identity's event or snapshot arrives. The event (or a second request of theirs) can create the
    /// profile at the same moment; the insert that loses reads the winner's, rather than answering 500.
    /// </summary>
    internal static async Task<Profile> EnsureProfileAsync(ClaimsPrincipal user, SocialContext db, TimeProvider time, Branding brand, CancellationToken ct)
    {
        var id = UserId(user);
        if (await db.Profiles.FindAsync([id], ct) is { } profile)
        {
            return profile;
        }

        profile = new Profile
        {
            UserId = id,
            DisplayName = user.FindFirst("name")?.Value ?? user.FindFirst("preferred_username")?.Value ?? $"{brand.AppName} user",
            UpdatedAtUtc = time.GetUtcNow().UtcDateTime
        };
        db.Profiles.Add(profile);
        try
        {
            await db.SaveChangesAsync(ct);
            return profile;
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // Identity's profile event made the profile between the look-up and the save (a first visit right after
            // sign-up or a name change): theirs stands, with the name Identity sent.
            db.Entry(profile).State = EntityState.Detached;
            return await db.Profiles.SingleAsync(p => p.UserId == id, ct);
        }
    }

    /// <summary>
    /// Whether a save failed because the row is there already: two requests, or a request and an event, made it at once.
    /// </summary>
    internal static bool IsUniqueViolation(DbUpdateException ex) => ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}
