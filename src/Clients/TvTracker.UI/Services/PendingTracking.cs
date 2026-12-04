using System.Text.Json;
using TvTracker.UI.Models;

namespace TvTracker.UI.Services;

/// <summary>
/// Brings Tracking's saved answers up to date with the changes still queued, so that offline an episode marked watched
/// stays marked and Up Next moves on, a show followed is among the followed, and a list changed shows the change,
/// instead of the saved answer from before putting things back as they were.
/// <list type="bullet">
/// <item><b>What it reads:</b> the queued requests themselves (<see cref="TrackingClient"/> made them, so their
/// paths and bodies are its own), in order: the last change to an episode, a show or a list is the one that shows.
/// For what a request doesn't say (a show's title, the episode after the one marked) it reads the other answers
/// the phone has saved, and does without where there is none.</item>
/// <item><b>What it can't know:</b> a season, or everything up to an episode, marked at once names no episodes;
/// they are worked out from the seasons the phone has saved, so a season never opened stays as it was until the
/// service answers. A show followed offline joins Up Next from its saved page and seasons the same way. Progress counts aren't worked out either: they arrive with the next answer from the service.</item>
/// </list>
/// </summary>
internal static class PendingTracking
{
    private const string WatchedPath = "api/v1/watched";
    private const string FollowsPath = "api/v1/follows/";
    private const string ListsPath = "api/v1/lists/";

    private static IEnumerable<(PendingRequest Change, string Path)> Ours(Waiting waiting) =>
        waiting.Queue.Where(c => c.Client == ApiClients.Tracking).Select(c => (c, c.Url.Split('?')[0]));

    /// <summary>
    /// The episodes queued changes mark, and whether the last of them marked each watched. A change that names a
    /// season, or everything up to an episode, is read as the service will read it, from the seasons the phone has
    /// saved: the episodes with a season number above 0 that had aired when the change was made.
    /// </summary>
    private static async Task<Dictionary<Guid, bool>> WatchedMarksAsync(Waiting waiting)
    {
        var marks = new Dictionary<Guid, bool>();
        foreach (var (change, path) in Ours(waiting))
        {
            if (change.Method == "POST" && path == WatchedPath && change.Body is { } body
                && JsonSerializer.Deserialize<MarkWatched>(body, ApiClientBase.JsonOptions) is { } mark)
            {
                foreach (var id in mark.EpisodeIds is { Count: > 0 } ids ? ids : await NamedAsync(waiting, mark, change.CreatedAtUtc))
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

    /// <summary>
    /// The episodes a mark names without listing them: a season's, everything up to an episode, or the whole show's.
    /// Only what saved seasons hold: a season never opened adds nothing, and an "up to" whose episode is in none of
    /// them marks that episode alone.
    /// </summary>
    private static async Task<IReadOnlyList<Guid>> NamedAsync(Waiting waiting, MarkWatched mark, DateTimeOffset at)
    {
        if (mark.ShowId is not { } showId)
        {
            return [];
        }
        var upTo = mark.SeasonNumber is null ? mark.UpToEpisodeId : null;
        var numbers = mark.SeasonNumber is { } one ? [one]
            : (await ShowAsync(waiting, showId))?.Seasons.Select(s => s.Number).Order().ToList() ?? [];
        var episodes = new List<Episode>();
        // Specials (season 0) are read only to place an "up to" that is one of them: no mark takes them in otherwise.
        foreach (var number in numbers.Where(n => n > 0 || (n == 0 && upTo is not null)))
        {
            if (await waiting.SavedAsync<SeasonDetail>(ApiClients.Catalog, $"api/v1/shows/{showId}/seasons/{number}") is { } season)
            {
                episodes.AddRange(season.Episodes);
            }
        }
        var aired = episodes.Where(e => e.SeasonNumber > 0 && e.AirsAtUtc <= at);
        if (upTo is { } last)
        {
            // The episode itself counts whatever is known of it: unaired it was watched early, and in no saved
            // season the service will still mark it.
            aired = episodes.FirstOrDefault(e => e.Id == last) is { } target
                ? aired.Where(e => e.SeasonNumber < target.SeasonNumber || (e.SeasonNumber == target.SeasonNumber && e.EpisodeNumber <= target.EpisodeNumber))
                : [];
            return [.. aired.Select(e => e.Id).Append(last).Distinct()];
        }
        return [.. aired.Select(e => e.Id).Distinct()];
    }

    internal static async Task<ShowProgress?> ProgressAsync(ShowProgress? saved, Waiting waiting)
    {
        if (saved is null || await WatchedMarksAsync(waiting) is not { Count: > 0 } marks)
        {
            return saved;
        }
        // An episode of another show marked meanwhile lands here too; nothing on this show's page asks about it.
        var watched = saved.WatchedEpisodeIds.Where(id => marks.GetValueOrDefault(id, true))
            .Union(marks.Where(m => m.Value).Select(m => m.Key)).ToList();
        return saved with { WatchedEpisodeIds = watched };
    }

    internal static async Task<List<UpNextItem>?> UpNextAsync(List<UpNextItem>? saved, Waiting waiting)
    {
        if (saved is null)
        {
            return saved;
        }
        var marks = await WatchedMarksAsync(waiting);
        var follows = FollowChanges(waiting);
        var list = new List<UpNextItem>();
        foreach (var item in saved)
        {
            // Up Next is the shows being watched: one unfollowed, or moved to another status, has left it.
            if (follows.TryGetValue(item.ShowId, out var follow) && follow?.Status != WatchStatus.Watching)
            {
                continue;
            }
            if (!marks.GetValueOrDefault(item.Episode.EpisodeId))
            {
                list.Add(item);
            }
            else if (await AfterAsync(item, marks, waiting) is { } next)
            {
                list.Add(next);
            }
        }
        // Followed, or moved to Watching, offline: the show joins the list where the service would put it.
        foreach (var (showId, _) in follows.Where(f => f.Value?.Status == WatchStatus.Watching && saved.All(i => i.ShowId != f.Key)).OrderBy(f => f.Value!.Value.At))
        {
            if (await StartedAsync(showId, marks, waiting) is { } started)
            {
                var before = list.FindIndex(i => started.HasAired
                    ? !i.HasAired || i.Episode.AirsAtUtc < started.Episode.AirsAtUtc
                    : !i.HasAired && i.Episode.AirsAtUtc > started.Episode.AirsAtUtc);
                list.Insert(before < 0 ? list.Count : before, started);
            }
        }
        return list;
    }

    /// <summary>
    /// The place on Up Next of a show that wasn't there when the list was saved, as the service picks it: of its
    /// episodes that aren't watched and have an air date, the first that has aired, else the first still to air.
    /// Read from the show's saved page and its saved seasons in order, as far as they go without a gap: null when
    /// the page was never opened, or when no aired episode is left in the seasons read and a later one wasn't opened,
    /// so what is next can't be told. The counts are of the seasons read; the service's replace them when it answers.
    /// </summary>
    private static async Task<UpNextItem?> StartedAsync(Guid showId, Dictionary<Guid, bool> marks, Waiting waiting)
    {
        if (await ShowAsync(waiting, showId) is not { } show)
        {
            return null;
        }
        var watched = (await waiting.SavedAsync<ShowProgress>(ApiClients.Tracking, $"api/v1/progress/{showId}"))?.WatchedEpisodeIds.ToHashSet() ?? [];
        var episodes = new List<Episode>();
        var all = true;
        foreach (var number in show.Seasons.Select(s => s.Number).Where(n => n > 0).Order())
        {
            if (await waiting.SavedAsync<SeasonDetail>(ApiClients.Catalog, $"api/v1/shows/{showId}/seasons/{number}") is not { } season)
            {
                all = false;
                break;
            }
            episodes.AddRange(season.Episodes.Where(e => e.AirsAtUtc is not null).OrderBy(e => e.EpisodeNumber));
        }
        var aired = episodes.Where(e => e.AirsAtUtc <= waiting.Now).ToList();
        var left = episodes.Where(e => !marks.GetValueOrDefault(e.Id, watched.Contains(e.Id))).ToList();
        var nextAired = left.FirstOrDefault(e => e.AirsAtUtc <= waiting.Now);
        if ((nextAired ?? (all ? left.FirstOrDefault() : null)) is not { } next)
        {
            return null;
        }
        var watchedCount = aired.Count - left.Count(e => e.AirsAtUtc <= waiting.Now);
        return new UpNextItem(showId, show.Title, show.PosterUrl,
            new EpisodeRef(next.Id, showId, next.SeasonNumber, next.EpisodeNumber, next.Title, next.AirsAtUtc, next.RuntimeMinutes),
            nextAired is not null, aired.Count - watchedCount, watchedCount, aired.Count);
    }

    /// <summary>
    /// The show's place on Up Next once its episode is marked, as the service picks it: of the episodes after it, in
    /// its season or the next, that aren't watched and have an air date, the first that has aired, else the first
    /// still to air. Null, and the show leaves the list until the service says what is next, when what is watched
    /// isn't saved (the show's page was never opened), a season wasn't opened, or nothing is left.
    /// </summary>
    private static async Task<UpNextItem?> AfterAsync(UpNextItem item, Dictionary<Guid, bool> marks, Waiting waiting)
    {
        if (await waiting.SavedAsync<ShowProgress>(ApiClients.Tracking, $"api/v1/progress/{item.ShowId}") is not { } progress)
        {
            return null;
        }
        var watched = progress.WatchedEpisodeIds.ToHashSet();
        var passed = 1;
        var left = new List<Episode>();
        foreach (var season in new[] { item.Episode.SeasonNumber, item.Episode.SeasonNumber + 1 })
        {
            if (await waiting.SavedAsync<SeasonDetail>(ApiClients.Catalog, $"api/v1/shows/{item.ShowId}/seasons/{season}") is not { } detail)
            {
                break;
            }
            foreach (var e in detail.Episodes.OrderBy(e => e.EpisodeNumber).Where(e => season > item.Episode.SeasonNumber || e.EpisodeNumber > item.Episode.EpisodeNumber))
            {
                if (marks.GetValueOrDefault(e.Id, watched.Contains(e.Id)))
                {
                    passed += left.Count == 0 && marks.GetValueOrDefault(e.Id) && !watched.Contains(e.Id) ? 1 : 0;
                }
                else if (e.AirsAtUtc is not null)
                {
                    left.Add(e);
                }
            }
            if (left.Count > 0)
            {
                break;
            }
        }
        if ((left.FirstOrDefault(e => e.AirsAtUtc <= waiting.Now) ?? left.FirstOrDefault()) is not { } next)
        {
            return null;
        }
        var aired = next.AirsAtUtc <= waiting.Now;
        return item with
        {
            Episode = new EpisodeRef(next.Id, item.ShowId, next.SeasonNumber, next.EpisodeNumber, next.Title, next.AirsAtUtc, next.RuntimeMinutes),
            HasAired = aired,
            RemainingAired = Math.Max(aired ? 1 : 0, item.RemainingAired - passed),
            WatchedCount = Math.Min(item.AiredCount, item.WatchedCount + passed)
        };
    }

    /// <summary>
    /// What queued changes did to each show's follow: null for unfollowed, else the status it was last given and when.
    /// </summary>
    private static Dictionary<Guid, (WatchStatus Status, DateTimeOffset At)?> FollowChanges(Waiting waiting)
    {
        var changes = new Dictionary<Guid, (WatchStatus, DateTimeOffset)?>();
        foreach (var (change, path) in Ours(waiting))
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

    private sealed record ShowBody(Guid ShowId);

    private sealed record ListBody(string? Name, string? Description, bool? Shared);

    /// <summary>
    /// The show as its page was last saved, for the title and poster of one followed or listed offline; null when its
    /// page was never opened. The page is saved under the member's region, so that is read first, and then the region
    /// a page gets before the profile is known.
    /// </summary>
    private static async Task<ShowDetail?> ShowAsync(Waiting waiting, Guid showId)
    {
        var region = (await waiting.SavedAsync<Profile>(ApiClients.Identity, "api/v1/profile"))?.Region ?? DefaultRegion;
        return await SavedShowAsync(waiting, showId, region)
            ?? (region == DefaultRegion ? null : await SavedShowAsync(waiting, showId, DefaultRegion));
    }

    // What a page is saved under when it was opened before the profile was known.
    private const string DefaultRegion = "US";

    private static Task<ShowDetail?> SavedShowAsync(Waiting waiting, Guid showId, string region) =>
        waiting.SavedAsync<ShowDetail>(ApiClients.Catalog, $"api/v1/shows/{showId}?region={Uri.EscapeDataString(region)}");

    private static async Task<Follow> NewFollowAsync(Waiting waiting, Guid showId, WatchStatus status, DateTimeOffset at)
    {
        var show = await ShowAsync(waiting, showId);
        return new Follow(showId, show?.Title, show?.PosterUrl, show?.Status, status, 0, 0, at.UtcDateTime);
    }

    internal static async Task<Follow?> FollowAsync(Follow? saved, Waiting waiting, Guid showId) =>
        !FollowChanges(waiting).TryGetValue(showId, out var change) ? saved
        : change is not { } now ? null
        : saved is null ? await NewFollowAsync(waiting, showId, now.Status, now.At)
        : saved with { Status = now.Status };

    internal static async Task<List<Follow>?> FollowsAsync(List<Follow>? saved, Waiting waiting, WatchStatus? only)
    {
        if (saved is null || FollowChanges(waiting) is not { Count: > 0 } changes)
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

    /// <summary>
    /// The queued changes to lists, in order: the list, what was done to it, and the show for an item put in or taken out.
    /// </summary>
    private static IEnumerable<(Guid ListId, PendingRequest Change, Guid? ShowId)> ListChanges(Waiting waiting)
    {
        foreach (var (change, path) in Ours(waiting))
        {
            if (!path.StartsWith(ListsPath, StringComparison.Ordinal))
            {
                continue;
            }
            var parts = path[ListsPath.Length..].Split('/');
            if (!Guid.TryParse(parts[0], out var listId))
            {
                continue;
            }
            if (parts.Length == 1 && change.Method is "PUT" or "DELETE")
            {
                yield return (listId, change, null);
            }
            else if (parts.Length >= 2 && parts[1] == "items")
            {
                var showId = change.Method == "DELETE" && parts.Length == 3 && Guid.TryParse(parts[2], out var taken) ? taken
                    : change.Method == "POST" && change.Body is { } body ? JsonSerializer.Deserialize<ShowBody>(body, ApiClientBase.JsonOptions)?.ShowId
                    : null;
                if (showId is { } id && id != Guid.Empty)
                {
                    yield return (listId, change, id);
                }
            }
        }
    }

    private static ListBody? Renamed(PendingRequest change) =>
        change.Body is { } body ? JsonSerializer.Deserialize<ListBody>(body, ApiClientBase.JsonOptions) : null;

    internal static Task<List<ListSummary>?> ListsAsync(List<ListSummary>? saved, Waiting waiting)
    {
        if (saved is null)
        {
            return Task.FromResult(saved);
        }
        var lists = saved.ToDictionary(l => l.Id);
        foreach (var (listId, change, showId) in ListChanges(waiting))
        {
            if (!lists.TryGetValue(listId, out var list))
            {
                continue;
            }
            if (showId is not null)
            {
                // The count only: whether the show was already in it isn't known from here.
                lists[listId] = list with { ItemCount = Math.Max(0, list.ItemCount + (change.Method == "POST" ? 1 : -1)) };
            }
            else if (change.Method == "DELETE")
            {
                lists.Remove(listId);
            }
            else if (Renamed(change) is { Name: { } name } given)
            {
                lists[listId] = list with { Name = name, Description = given.Description, Shared = given.Shared ?? list.Shared };
            }
        }
        return Task.FromResult<List<ListSummary>?>([.. saved.Where(l => lists.ContainsKey(l.Id)).Select(l => lists[l.Id])]);
    }

    internal static async Task<ListDetail?> ListAsync(ListDetail? saved, Waiting waiting, Guid id)
    {
        foreach (var (_, change, showId) in ListChanges(waiting).Where(c => c.ListId == id))
        {
            if (saved is null)
            {
                return null;
            }
            if (showId is not { } show)
            {
                if (change.Method == "DELETE")
                {
                    saved = null;
                }
                else if (Renamed(change) is { Name: { } name } given)
                {
                    saved = saved with { Name = name, Description = given.Description, Shared = given.Shared ?? saved.Shared };
                }
            }
            else if (change.Method == "DELETE")
            {
                saved = saved with { Items = [.. saved.Items.Where(i => i.ShowId != show)] };
            }
            else if (saved.Items.All(i => i.ShowId != show))
            {
                var known = await ShowAsync(waiting, show);
                saved = saved with
                {
                    Items = [.. saved.Items, new ListItem(show, known?.Title, known?.PosterUrl, saved.Items.Count == 0 ? 1 : saved.Items.Max(i => i.Position) + 1, change.CreatedAtUtc.UtcDateTime)]
                };
            }
        }
        return saved;
    }
}
