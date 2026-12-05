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
/// service answers. A show followed offline joins Up Next from its saved page and seasons the same way. Progress
/// counts aren't worked out either: they arrive with the next answer from the service.</item>
/// <item><b>Where:</b> episodes watched and Up Next in <see cref="PendingWatched"/>, the shows followed in
/// <see cref="PendingFollows"/>, lists in <see cref="PendingLists"/>; here is what all three read.</item>
/// </list>
/// </summary>
internal static class PendingTracking
{
    /// <summary>
    /// Tracking's own queued changes, oldest first, each with its path without the query.
    /// </summary>
    internal static IEnumerable<(PendingRequest Change, string Path)> Ours(Waiting waiting) =>
        waiting.Queue.Where(c => c.Client == ApiClients.Tracking).Select(c => (c, c.Url.Split('?')[0]));

    /// <summary>
    /// The show as its page was last saved, for the title and poster of one followed or listed offline; null when its
    /// page was never opened. The page is saved under the member's region, so that is read first, and then the region
    /// a page gets before the profile is known.
    /// </summary>
    internal static async Task<ShowDetail?> ShowAsync(Waiting waiting, Guid showId)
    {
        var region = (await waiting.SavedAsync<Profile>(ApiClients.Identity, "api/v1/profile"))?.Region ?? DefaultRegion;
        return await SavedShowAsync(waiting, showId, region)
            ?? (region == DefaultRegion ? null : await SavedShowAsync(waiting, showId, DefaultRegion));
    }

    // What a page is saved under when it was opened before the profile was known.
    private const string DefaultRegion = "US";

    private static Task<ShowDetail?> SavedShowAsync(Waiting waiting, Guid showId, string region) =>
        waiting.SavedAsync<ShowDetail>(ApiClients.Catalog, $"api/v1/shows/{showId}?region={Uri.EscapeDataString(region)}");
}
