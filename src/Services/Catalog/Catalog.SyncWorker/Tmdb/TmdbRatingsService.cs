using Catalog.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Catalog.SyncWorker.Tmdb;

/// <summary>
/// What TMDB's users rate each show, kept on the show beside the provider's own rating. Each round asks about the
/// most popular shows not asked about within <see cref="TmdbOptions.RefreshDays"/>.
/// <list type="bullet">
/// <item><b>Off without a token.</b> Shows keep whatever TMDB rating they have.</item>
/// <item><b>Which show:</b> by IMDb id only. A show the provider gave no IMDb id for is never asked about: a match
/// by title could put another show's rating on it.</item>
/// <item><b>Not known, or no votes yet:</b> the show has no TMDB rating; it is asked about again when its turn comes.</item>
/// <item><b>Gently:</b> one request at a time at <see cref="TmdbOptions.RequestsPerMinute"/>; a failure ends the
/// round, and a refused token stops the asking for <see cref="RefusedWait"/>.</item>
/// </list>
/// </summary>
public sealed partial class TmdbRatingsService(IServiceScopeFactory scopeFactory, TmdbClient client, IOptions<TmdbOptions> options,
    TimeProvider time, ILogger<TmdbRatingsService> logger) : BackgroundService
{
    private const int Batch = 50;
    private static readonly TimeSpan FirstDelay = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan Round = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RefusedWait = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(options.Value.Token))
        {
            TurnedOff(logger);
            return;
        }
        TurnedOn(logger);
        await Task.Delay(FirstDelay, time, stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = Round;
            try
            {
                await AskAsync(stoppingToken);
            }
            catch (TmdbRefusedException ex)
            {
                wait = RefusedWait;
                Refused(logger, ex.Message, wait);
            }
            // Not only "not an OperationCanceledException": a request that times out is a TaskCanceledException too, and
            // one escaping here would stop the whole service.
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                RoundFailed(logger, ex, Round);
            }
            await Task.Delay(wait, time, stoppingToken);
        }
    }

    /// <summary>
    /// Asks about one batch of shows; how many it asked about.
    /// </summary>
    internal async Task<int> AskAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CatalogContext>();
        var staleBefore = time.GetUtcNow().UtcDateTime.AddDays(-Math.Max(1, options.Value.RefreshDays));
        var due = await db.Shows.AsNoTracking()
            .Where(s => s.ImdbId != null && s.ImdbId != "" && (s.TmdbCheckedAtUtc == null || s.TmdbCheckedAtUtc < staleBefore))
            .OrderByDescending(s => s.Popularity)
            .Select(s => new { s.Id, s.ImdbId })
            .Take(Batch)
            .ToListAsync(ct);

        var pause = TimeSpan.FromMinutes(1.0 / Math.Clamp(options.Value.RequestsPerMinute, 1, 600));
        var found = 0;
        foreach (var show in due)
        {
            var answer = await client.ShowByImdbAsync(show.ImdbId!, ct);
            await ApplyAsync(db, show.Id, answer, time.GetUtcNow().UtcDateTime, ct);
            found += answer is null ? 0 : 1;
            await Task.Delay(pause, time, ct);
        }
        if (due.Count > 0)
        {
            Asked(logger, due.Count, found);
        }
        return due.Count;
    }

    /// <summary>
    /// Stores one answer on the show. <paramref name="answer"/> is null when TMDB doesn't know the show; a show it
    /// knows but nobody has voted on has its id and no rating.
    /// </summary>
    internal static Task ApplyAsync(CatalogContext db, Guid showId, TmdbShow? answer, DateTime nowUtc, CancellationToken ct)
    {
        var rated = answer is { VoteCount: > 0 };
        var (id, rating, votes) = (answer?.Id, rated ? answer!.VoteAverage : (double?)null, rated ? answer!.VoteCount : (int?)null);
        return db.Shows.Where(s => s.Id == showId).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.TmdbId, id)
            .SetProperty(x => x.TmdbRating, rating)
            .SetProperty(x => x.TmdbVotes, votes)
            .SetProperty(x => x.TmdbCheckedAtUtc, nowUtc), ct);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "TMDB ratings: off, since there is no API token (Tmdb:Token)")]
    private static partial void TurnedOff(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "TMDB ratings: on")]
    private static partial void TurnedOn(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "TMDB ratings: {Reason} Check Tmdb:Token; trying again in {Wait}")]
    private static partial void Refused(ILogger logger, string reason, TimeSpan wait);

    [LoggerMessage(Level = LogLevel.Warning, Message = "TMDB ratings: the round failed; trying again in {Round}")]
    private static partial void RoundFailed(ILogger logger, Exception exception, TimeSpan round);

    [LoggerMessage(Level = LogLevel.Information, Message = "TMDB ratings: asked about {Shows} shows; it knows {Found}")]
    private static partial void Asked(ILogger logger, int shows, int found);
}
