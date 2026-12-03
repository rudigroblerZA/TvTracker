using System.Text.Json;
using TvTracker.UI.Models;

namespace TvTracker.UI.Services;

/// <summary>
/// Brings Tracking's saved answers up to date with the changes still queued, so that offline an episode marked watched
/// stays marked and leaves Up Next, and a show unfollowed stays gone, instead of the saved answer from before putting
/// things back as they were.
/// <list type="bullet">
/// <item><b>What it reads:</b> the queued requests themselves (<see cref="TrackingClient"/> made them, so their
/// paths and bodies are its own), in order: the last change to an episode or a show is the one that shows.</item>
/// <item><b>What it can't know:</b> a whole season, or everything up to an episode, marked at once names no
/// episodes, so the saved answer isn't changed for it; the show page keeps what it ticked while it is open.
/// Counts and the next episode aren't worked out either: they arrive with the next answer from the service.</item>
/// </list>
/// </summary>
internal static class PendingTracking
{
    private const string WatchedPath = "api/v1/watched";
    private const string FollowsPath = "api/v1/follows/";

    /// <summary>
    /// The episodes queued changes name, and whether the last of them marked each watched.
    /// </summary>
    internal static Dictionary<Guid, bool> WatchedMarks(IReadOnlyList<PendingRequest> queue)
    {
        var marks = new Dictionary<Guid, bool>();
        foreach (var change in queue.Where(c => c.Client == ApiClients.Tracking))
        {
            var path = change.Url.Split('?')[0];
            if (change.Method == "POST" && path == WatchedPath && change.Body is { } body
                && JsonSerializer.Deserialize<MarkWatched>(body, ApiClientBase.JsonOptions)?.EpisodeIds is { } ids)
            {
                foreach (var id in ids)
                {
                    marks[id] = true;
                }
            }
            else if (change.Method == "DELETE" && path.StartsWith(WatchedPath + "/", StringComparison.Ordinal) && Guid.TryParse(path[(WatchedPath.Length + 1)..], out var id))
            {
                marks[id] = false;
            }
        }
        return marks;
    }

    internal static ShowProgress? Progress(ShowProgress? saved, IReadOnlyList<PendingRequest> queue)
    {
        if (saved is null || WatchedMarks(queue) is not { Count: > 0 } marks)
        {
            return saved;
        }
        // An episode of another show marked meanwhile lands here too; nothing on this show's page asks about it.
        var watched = saved.WatchedEpisodeIds.Where(id => marks.GetValueOrDefault(id, true))
            .Union(marks.Where(m => m.Value).Select(m => m.Key)).ToList();
        return saved with { WatchedEpisodeIds = watched };
    }

    internal static List<UpNextItem>? UpNext(List<UpNextItem>? saved, IReadOnlyList<PendingRequest> queue)
    {
        if (saved is null || WatchedMarks(queue) is not { Count: > 0 } marks)
        {
            return saved;
        }
        // The episode after it isn't known here, so the show leaves the list until the service says what is next.
        return [.. saved.Where(item => !marks.GetValueOrDefault(item.Episode.EpisodeId))];
    }

    /// <summary>
    /// What queued changes did to each show's follow: null for unfollowed, else the status it was last given.
    /// </summary>
    private static Dictionary<Guid, WatchStatus?> FollowChanges(IReadOnlyList<PendingRequest> queue)
    {
        var changes = new Dictionary<Guid, WatchStatus?>();
        foreach (var change in queue.Where(c => c.Client == ApiClients.Tracking))
        {
            var path = change.Url.Split('?')[0];
            if (!path.StartsWith(FollowsPath, StringComparison.Ordinal) || !Guid.TryParse(path[FollowsPath.Length..].Split('/')[0], out var showId))
            {
                continue;
            }
            if (change.Method == "DELETE")
            {
                changes[showId] = null;
            }
            else if (change.Body is { } body && JsonSerializer.Deserialize<StatusBody>(body, ApiClientBase.JsonOptions) is { } given)
            {
                changes[showId] = given.Status;
            }
        }
        return changes;
    }

    private sealed record StatusBody(WatchStatus Status);

    internal static Follow? FollowNow(Follow? saved, IReadOnlyList<PendingRequest> queue, Guid showId) =>
        !FollowChanges(queue).TryGetValue(showId, out var status) ? saved
        : status is not { } now ? null
        // Followed offline and never seen followed: its title isn't known here, and the show page has its own.
        : saved is null ? new Follow(showId, null, null, null, now, 0, 0, queue[^1].CreatedAtUtc.UtcDateTime)
        : saved with { Status = now };

    internal static List<Follow>? FollowsNow(List<Follow>? saved, IReadOnlyList<PendingRequest> queue, WatchStatus? only)
    {
        if (saved is null || FollowChanges(queue) is not { Count: > 0 } changes)
        {
            return saved;
        }
        // A show followed offline isn't added: the list shows titles and posters this doesn't have.
        return [.. saved.Select(f => changes.TryGetValue(f.ShowId, out var status) ? status is { } now ? f with { Status = now } : null : f)
            .OfType<Follow>().Where(f => only is null || f.Status == only)];
    }
}
