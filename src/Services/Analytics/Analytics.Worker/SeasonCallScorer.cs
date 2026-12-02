using Analytics.Data;
using Microsoft.EntityFrameworkCore;

namespace Analytics.Worker;

/// <summary>
/// Scores "Call it" predictions (<see cref="SeasonCall"/>) once their season is over, by the engine's rule
/// (<see cref="Calls.SeasonScore"/>): the season's average provider rating over its aired regular episodes, once the
/// season verdict called it, a later season has aired, or the show has ended, and it has enough rated episodes; until
/// then its calls wait. This loads what the rule reads and stores the score. Run after each insights run, so the
/// verdicts it reads are the latest.
/// </summary>
public sealed partial class SeasonCallScorer(AnalyticsContext db, TimeProvider time, ILogger<SeasonCallScorer> logger)
{
    private sealed record VerdictRow(Guid ShowId, int? Season);

    public async Task ScoreAsync(CancellationToken ct)
    {
        var open = await db.SeasonCalls.AsNoTracking().Where(c => c.ScoredAtUtc == null)
            .Select(c => new { c.ShowId, c.SeasonNumber }).Distinct().ToListAsync(ct);
        if (open.Count == 0)
        {
            return;
        }

        var now = time.GetUtcNow();
        var showIds = open.Select(o => o.ShowId).Distinct().ToList();
        var ended = (await db.Shows.AsNoTracking()
            .Ended().Where(s => showIds.Contains(s.ShowId))
            .Select(s => s.ShowId).ToListAsync(ct)).ToHashSet();
        var episodes = (await db.Episodes.AsNoTracking()
                .AiredRegular(now).Where(e => showIds.Contains(e.ShowId))
                .Select(e => new { e.ShowId, e.SeasonNumber, e.ExternalRating })
                .ToListAsync(ct))
            .ToLookup(e => e.ShowId);
        // Only the verdict's season number, by jsonb path, rather than every open show's whole document.
        var verdicts = (await db.Database
                .SqlQuery<VerdictRow>($"SELECT \"ShowId\", (\"Document\"->{InsightDocuments.Paths.SeasonVerdict}->>{InsightDocuments.Paths.Number})::int AS \"Season\" FROM show_insights WHERE \"ShowId\" = ANY({showIds})")
                .ToListAsync(ct))
            .ToDictionary(v => v.ShowId, v => v.Season);

        var scored = 0;
        foreach (var season in open)
        {
            if (Calls.SeasonScore(season.SeasonNumber, verdicts.GetValueOrDefault(season.ShowId), ended.Contains(season.ShowId),
                    episodes[season.ShowId].Select(e => (e.SeasonNumber, e.ExternalRating))) is not { } actual)
            {
                continue;
            }

            scored += await db.SeasonCalls
                .Where(c => c.ShowId == season.ShowId && c.SeasonNumber == season.SeasonNumber && c.ScoredAtUtc == null)
                .ExecuteUpdateAsync(c => c.SetProperty(x => x.Actual, actual).SetProperty(x => x.ScoredAtUtc, now.UtcDateTime), ct);
        }
        if (scored > 0)
        {
            SeasonCallsScored(logger, scored);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Scored {Calls} season calls")]
    private static partial void SeasonCallsScored(ILogger logger, int calls);
}
