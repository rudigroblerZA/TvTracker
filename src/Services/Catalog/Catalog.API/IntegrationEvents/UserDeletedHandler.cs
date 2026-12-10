using Catalog.Data;
using Microsoft.EntityFrameworkCore;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Catalog.API.IntegrationEvents;

/// <summary>
/// Removes what a member who deleted their account did here: what they followed, watched, listed, rated and wrote.
/// </summary>
public sealed class UserDeletedHandler(CatalogContext db) : IIntegrationEventHandler<UserDeletedIntegrationEvent>
{
    internal const string FormerModerator = "a former moderator";

    public async Task HandleAsync(UserDeletedIntegrationEvent e, CancellationToken ct)
    {
        // First: from here on an event about them that arrives late is skipped, not applied.
        await db.MarkErasedAsync(e.UserId, ct);

        // What they followed, watched and kept in lists; a favourite-character vote goes with its watch.
        await db.WatchedEpisodes.Where(w => w.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.Follows.Where(f => f.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.Lists.Where(l => l.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.Plans.Where(p => p.UserId == e.UserId).ExecuteDeleteAsync(ct);
        // What they did as a moderator stays, in the log and on the corrections they reviewed, without their name:
        // the corrections first, while the log still says which were theirs.
        var reviewed = db.ModerationActions.Where(a => a.ModeratorId == e.UserId && a.TargetKind == Apis.CommunityApi.CorrectionKind).Select(a => a.TargetId);
        await db.Corrections.Where(c => reviewed.Contains(c.Id)).ExecuteUpdateAsync(s => s.SetProperty(c => c.ReviewedBy, FormerModerator), ct);
        await db.ModerationActions.Where(a => a.ModeratorId == e.UserId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.ModeratorId, "").SetProperty(a => a.ModeratorName, FormerModerator), ct);

        await db.ShowRatings.Where(r => r.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.EpisodeRatings.Where(r => r.UserId == e.UserId).ExecuteDeleteAsync(ct);
        var comments = db.Comments.Where(c => c.UserId == e.UserId).Select(c => c.Id);
        await db.Flags.Where(f => f.TargetKind == "comment" && comments.Contains(f.TargetId)).ExecuteDeleteAsync(ct);
        await db.Comments.Where(c => c.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.Reactions.Where(r => r.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.CharacterVotes.Where(v => v.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.Duels.Where(d => d.UserId == e.UserId).ExecuteDeleteAsync(ct);

        // Their community insights go with the votes and flags on them; their own votes and flags go too.
        var insights = db.Insights.Where(i => i.UserId == e.UserId).Select(i => i.Id);
        await db.InsightVotes.Where(v => insights.Contains(v.InsightId) || v.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.Flags.Where(f => f.TargetKind == "insight" && insights.Contains(f.TargetId) || f.UserId == e.UserId).ExecuteDeleteAsync(ct);
        await db.Insights.Where(i => i.UserId == e.UserId).ExecuteDeleteAsync(ct);
        // Corrections already applied stay in the catalog; the suggestions themselves are theirs and go.
        await db.Corrections.Where(c => c.UserId == e.UserId).ExecuteDeleteAsync(ct);
    }
}
