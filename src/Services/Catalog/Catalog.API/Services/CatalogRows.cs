using Catalog.Data;
using Microsoft.EntityFrameworkCore;
using TvTracker.IntegrationEvents;

namespace Catalog.API.Services;

/// <summary>
/// What following, watching and lists read of a show: enough to name it and count it, without its page's worth of text.
/// </summary>
public sealed class ShowRow
{
    public Guid ShowId { get; init; }
    public required string Title { get; init; }
    public string? PosterUrl { get; init; }
    public ShowStatus Status { get; init; }
    public List<string> Genres { get; init; } = [];
}

/// <summary>
/// What following and watching read of an episode: where it sits in its show, and when it airs.
/// </summary>
public sealed class EpisodeRow
{
    public Guid EpisodeId { get; init; }
    public Guid ShowId { get; init; }
    public int SeasonNumber { get; init; }
    public int EpisodeNumber { get; init; }
    public required string Title { get; init; }
    public DateTimeOffset? AirsAtUtc { get; init; }
    public int? RuntimeMinutes { get; init; }
}

public static class CatalogRows
{
    /// <summary>
    /// The catalog's shows as <see cref="ShowRow"/>s, to filter further; read-only.
    /// </summary>
    public static IQueryable<ShowRow> ShowRows(this CatalogContext db) => db.Shows.AsNoTracking().Select(s => new ShowRow
    {
        ShowId = s.Id,
        Title = s.Title,
        PosterUrl = s.PosterUrl,
        Status = s.Status,
        Genres = s.Genres
    });

    /// <summary>
    /// The catalog's episodes as <see cref="EpisodeRow"/>s, to filter further; read-only.
    /// </summary>
    public static IQueryable<EpisodeRow> EpisodeRows(this CatalogContext db) => db.Episodes.AsNoTracking().Select(e => new EpisodeRow
    {
        EpisodeId = e.Id,
        ShowId = e.ShowId,
        SeasonNumber = e.SeasonNumber,
        EpisodeNumber = e.EpisodeNumber,
        Title = e.Title,
        AirsAtUtc = e.AirsAtUtc,
        RuntimeMinutes = e.RuntimeMinutes
    });
}
