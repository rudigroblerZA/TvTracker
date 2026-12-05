using System.Text.Json;
using TvTracker.UI.Models;

namespace TvTracker.UI.Services;

/// <summary>
/// What queued changes do to the member's lists: renamed, deleted, and shows put in and taken out.
/// </summary>
internal static class PendingLists
{
    private const string ListsPath = "api/v1/lists/";

    private sealed record ShowBody(Guid ShowId);

    private sealed record ListBody(string? Name, string? Description, bool? Shared);

    /// <summary>
    /// The queued changes to lists, in order: the list, what was done to it, and the show for an item put in or taken out.
    /// </summary>
    private static IEnumerable<(Guid ListId, PendingRequest Change, Guid? ShowId)> ListChanges(Waiting waiting)
    {
        foreach (var (change, path) in PendingTracking.Ours(waiting))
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
                var known = await PendingTracking.ShowAsync(waiting, show);
                saved = saved with
                {
                    Items = [.. saved.Items, new ListItem(show, known?.Title, known?.PosterUrl, saved.Items.Count == 0 ? 1 : saved.Items.Max(i => i.Position) + 1, change.CreatedAtUtc.UtcDateTime)]
                };
            }
        }
        return saved;
    }
}
