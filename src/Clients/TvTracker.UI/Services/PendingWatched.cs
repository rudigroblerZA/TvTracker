using System.Text.Json;
using TvTracker.UI.Models;

namespace TvTracker.UI.Services;

/// <summary>
/// What queued changes do to the episodes watched: the saved progress of a show and the saved Up Next, brought up to
/// date with the marks still waiting and, for Up Next, the follows (<see cref="PendingFollows"/>).
/// </summary>
internal static class PendingWatched
{
    private const string WatchedPath = "api/v1/watched";

    /// <summary>
    /// The episodes queued changes mark, and whether the last of them marked each watched. A change that names a
    /// season, or everything up to an episode, is read as the service will read it, from the seasons the phone has
    /// saved: the episodes with a season number above 0 that had aired when the change was made.
    /// </summary>
    private static async Task<Dictionary<Guid, bool>> WatchedMarksAsync(Waiting waiting)
    {
        var marks = new Dictionary<Guid, bool>();
        foreach (var (change, path) in PendingTracking.Ours(waiting))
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
            : (await PendingTracking.ShowAsync(waiting, showId))?.Seasons.Select(s => s.Number).Order().ToList() ?? [];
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
        var follows = PendingFollows.Changes(waiting);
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
        if (await PendingTracking.ShowAsync(waiting, showId) is not { } show)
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
}
