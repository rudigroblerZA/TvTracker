using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Social.Data;

namespace Social.API.Apis;

// What a member reads of other people: the feed, search, a person's page and a list they share.
public static partial class SocialApi
{
    /// <summary>
    /// The newest activity of the people the caller follows and can see; page backwards with <paramref name="before"/>.
    /// </summary>
    private static async Task<Ok<FeedDto>> GetFeedAsync(
        ClaimsPrincipal user, SocialContext db, DateTime? before = null, CancellationToken ct = default)
    {
        var visible = Visibility.VisibleFollowees(db, UserId(user));
        var cutoff = before ?? DateTime.MaxValue;
        var items = await db.Activities.AsNoTracking()
            .Where(a => visible.Contains(a.UserId) && a.OccurredAtUtc < cutoff)
            .OrderByDescending(a => a.OccurredAtUtc)
            .Take(FeedPage + 1)
            .ToListAsync(ct);

        var page = items.Take(FeedPage).ToList();
        return TypedResults.Ok(new FeedDto(await ToDtosAsync(db, page, ct), items.Count > FeedPage ? page[^1].OccurredAtUtc : null));
    }

    /// <summary>
    /// By display name. Private profiles are found (by name only); blocked people aren't, either way round.
    /// </summary>
    private static async Task<Results<Ok<List<PersonDto>>, ValidationProblem>> SearchAsync(
        ClaimsPrincipal user, SocialContext db, string q = "", CancellationToken ct = default)
    {
        var term = q.Trim();
        if (term.Length < 2)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["q"] = ["Type at least 2 characters."] });
        }

        var me = UserId(user);
        var blocked = Visibility.BlockedWith(db, me);
        var pattern = $"%{term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
        var ids = await db.Profiles
            .Where(p => p.UserId != me && !blocked.Contains(p.UserId) && EF.Functions.ILike(p.DisplayName, pattern, "\\"))
            .OrderBy(p => p.DisplayName)
            .Select(p => p.UserId)
            .Take(SearchLimit)
            .ToListAsync(ct);
        return TypedResults.Ok(await PeopleAsync(db, me, ids, ct));
    }

    /// <summary>
    /// 404 for someone blocked either way, as if they didn't exist.
    /// </summary>
    private static async Task<Results<Ok<PersonPageDto>, NotFound>> GetPersonAsync(
        string userId, ClaimsPrincipal user, SocialContext db, CancellationToken ct)
    {
        var me = UserId(user);
        var profile = await db.Profiles.AsNoTracking().SingleOrDefaultAsync(p => p.UserId == userId, ct);
        var access = await Visibility.AccessAsync(db, me, profile, ct);
        if (!access.Exists)
        {
            return TypedResults.NotFound();
        }

        var person = (await PeopleAsync(db, me, [userId], ct)).Single();
        var activity = access.Activity
            ? await db.Activities.AsNoTracking().Where(a => a.UserId == userId).OrderByDescending(a => a.OccurredAtUtc).Take(PersonActivity).ToListAsync(ct)
            : [];
        var lists = access.Profile
            ? await db.SharedLists.AsNoTracking().Where(l => l.UserId == userId).OrderByDescending(l => l.UpdatedAtUtc)
                .Select(l => new SharedListSummaryDto(l.ListId, l.Name, l.Description, l.ShowIds.Count, l.UpdatedAtUtc)).ToListAsync(ct)
            : [];
        return TypedResults.Ok(new PersonPageDto(person, access.Activity, await ToDtosAsync(db, activity, ct), access.Profile, lists));
    }

    private static async Task<Results<Ok<SharedListDto>, NotFound>> GetListAsync(
        string userId, Guid listId, ClaimsPrincipal user, SocialContext db, CancellationToken ct)
    {
        var me = UserId(user);
        var profile = await db.Profiles.AsNoTracking().SingleOrDefaultAsync(p => p.UserId == userId, ct);
        var list = await db.SharedLists.AsNoTracking().SingleOrDefaultAsync(l => l.ListId == listId && l.UserId == userId, ct);
        if (list is null || !(await Visibility.AccessAsync(db, me, profile, ct)).Profile)
        {
            return TypedResults.NotFound();
        }

        var shows = await db.Shows.AsNoTracking().Where(s => list.ShowIds.Contains(s.ShowId)).ToDictionaryAsync(s => s.ShowId, ct);
        var owner = (await PeopleAsync(db, me, [userId], ct)).Single();
        return TypedResults.Ok(new SharedListDto(list.ListId, owner, list.Name, list.Description,
            list.ShowIds.Select(id => new ListShowDto(id, shows.GetValueOrDefault(id)?.Title, shows.GetValueOrDefault(id)?.PosterUrl)).ToList(),
            list.UpdatedAtUtc));
    }
}
