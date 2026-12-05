using System.Text.Json;
using TvTracker.UI.Models;

namespace TvTracker.UI.Services;

/// <summary>
/// What queued changes do to the shows followed: one followed offline is among them, one unfollowed is gone, and a
/// status changed shows changed.
/// </summary>
internal static class PendingFollows
{
    private const string FollowsPath = "api/v1/follows/";

    /// <summary>
    /// What queued changes did to each show's follow: null for unfollowed, else the status it was last given and when.
    /// </summary>
    internal static Dictionary<Guid, (WatchStatus Status, DateTimeOffset At)?> Changes(Waiting waiting)
    {
        var changes = new Dictionary<Guid, (WatchStatus, DateTimeOffset)?>();
        foreach (var (change, path) in PendingTracking.Ours(waiting))
        {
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
                changes[showId] = (given.Status, change.CreatedAtUtc);
            }
        }
        return changes;
    }

    private sealed record StatusBody(WatchStatus Status);

    private static async Task<Follow> NewFollowAsync(Waiting waiting, Guid showId, WatchStatus status, DateTimeOffset at)
    {
        var show = await PendingTracking.ShowAsync(waiting, showId);
        return new Follow(showId, show?.Title, show?.PosterUrl, show?.Status, status, 0, 0, at.UtcDateTime);
    }

    internal static async Task<Follow?> FollowAsync(Follow? saved, Waiting waiting, Guid showId) =>
        !Changes(waiting).TryGetValue(showId, out var change) ? saved
        : change is not { } now ? null
        : saved is null ? await NewFollowAsync(waiting, showId, now.Status, now.At)
        : saved with { Status = now.Status };

    internal static async Task<List<Follow>?> FollowsAsync(List<Follow>? saved, Waiting waiting, WatchStatus? only)
    {
        if (saved is null || Changes(waiting) is not { Count: > 0 } changes)
        {
            return saved;
        }
        var list = saved.Select(f => changes.TryGetValue(f.ShowId, out var change) ? change is { } now ? f with { Status = now.Status } : null : f)
            .OfType<Follow>().ToList();
        // Followed offline: newest first, as the service lists them, with what its saved page says of it.
        foreach (var (showId, change) in changes.Where(c => c.Value is not null && saved.All(f => f.ShowId != c.Key)).OrderBy(c => c.Value!.Value.At))
        {
            list.Insert(0, await NewFollowAsync(waiting, showId, change!.Value.Status, change.Value.At));
        }
        return [.. list.Where(f => only is null || f.Status == only)];
    }
}
