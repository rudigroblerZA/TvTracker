namespace TvTracker.InsightsEngine;

/// <summary>
/// A show's "Call it" panel: its next season to call, and the caller's calls on it.
/// </summary>
/// <param name="SeasonNumber">The season open to a call; null for an ended show (only past calls then).</param>
/// <param name="PremieresAtUtc">Its first dated episode, when one is listed.</param>
/// <param name="Mine">The caller's call on that season.</param>
/// <param name="Model">The forecast model's rating for it, with its 80% range; only once the caller has called, so it
/// doesn't anchor them.</param>
/// <param name="Crowd">Everyone's average call, with how many; only once the caller has called, and with 5+ callers.</param>
/// <param name="Past">The caller's earlier calls on this show, latest first.</param>
public record ShowCallDto(int? SeasonNumber, DateTimeOffset? PremieresAtUtc, double? Mine, CallRangeDto? Model, CrowdCallDto? Crowd,
    IReadOnlyList<CallDto> Past);

public record CallRangeDto(double Rating, double Low, double High);

public record CrowdCallDto(double Rating, int Callers);

/// <param name="State">"open" (before its premiere), "airing" (premiered, not over yet) or "scored".</param>
/// <param name="Model">The model's rating when the call was made; null when it had none.</param>
/// <param name="Actual">The season's average episode rating, once scored.</param>
/// <param name="BeatModel">Scored with a model: true when the caller was closer, false when the model was; null on a tie.</param>
public record CallDto(Guid ShowId, string Title, string? PosterUrl, int SeasonNumber, double Rating, double? Model, double? Actual,
    string State, bool? BeatModel, DateTimeOffset? PremieresAtUtc);

/// <param name="Scored">Calls scored so far; <paramref name="AverageMiss"/> is the caller's mean distance from the
/// actual rating, and <paramref name="ModelAverageMiss"/> the model's on the same calls (those it had a forecast for).</param>
public record CallRecordDto(int Scored, double? AverageMiss, double? ModelAverageMiss, int BeatModel, int ModelWon);

/// <param name="Suggestions">Followed running shows with a next season not called yet, soonest premiere first.</param>
public record MyCallsDto(CallRecordDto Record, IReadOnlyList<CallDto> Calls, IReadOnlyList<CallDto> Suggestions);

/// <summary>
/// Call it: predict a season's average episode rating before it premieres, and see whether you beat the forecast model
/// (<see cref="RatingForecast"/>) once it's over.
/// <list type="bullet">
/// <item><b>Which season:</b> a running show's next one, the season after the latest to air. A call can be made or
/// changed until its first episode airs; then it's locked.</item>
/// <item><b>No anchoring:</b> the model's forecast and the crowd's average are shown only after the caller has called.
/// The model's rating is kept with the call as it stood then, since the forecast moves as the show airs.</item>
/// <item><b>Scoring</b> is done by Analytics.Worker (<c>SeasonCallScorer</c>) with <see cref="SeasonScore"/>: the season's
/// average provider rating once it's over. A miss is the distance from it; beating the model is being closer than it was.</item>
/// <item><b>The privacy rule:</b> the crowd's average needs 5 or more callers.</item>
/// </list>
/// </summary>
public static class Calls
{
    internal const int MaxSuggestions = 12;

    /// <summary>
    /// Whether a number is a call: a rating from 1 to 10.
    /// </summary>
    internal static bool Accepts(double rating) => rating is >= 1 and <= 10;

    /// <summary>
    /// A call as it is kept: to one decimal, as ratings are shown.
    /// </summary>
    internal static double Kept(double rating) => Math.Round(rating, 1);

    /// <summary>
    /// Whether a show's seasons can still be called: it hasn't ended.
    /// </summary>
    internal static bool Open(ShowCopy show) => !show.HasEnded();

    /// <summary>
    /// The season a call is made on: the one after the latest to air, and the first for a show yet to air.
    /// </summary>
    internal static int OpenSeason(int? latestAired) => (latestAired ?? 0) + 1;

    /// <summary>
    /// Seasons to offer the viewer a call on: the open season of each show they follow that is still running, has aired
    /// something and isn't called yet. Those with a premiere date first, the soonest leading, then the rest by how
    /// popular the show is; <see cref="MaxSuggestions"/> at most.
    /// </summary>
    /// <param name="latestAired">The latest season to have aired, for the followed shows that have aired any.</param>
    /// <param name="called">The seasons the viewer has called already.</param>
    /// <param name="premieres">Each season's first dated episode, where there is one.</param>
    internal static List<CallDto> Suggestions(IEnumerable<Guid> followed, IReadOnlyDictionary<Guid, ShowCopy> shows,
        IReadOnlyDictionary<Guid, int> latestAired, IReadOnlySet<(Guid ShowId, int Season)> called,
        IReadOnlyDictionary<(Guid, int), DateTimeOffset?> premieres) => followed
        .Where(id => shows.TryGetValue(id, out var show) && Open(show) && latestAired.ContainsKey(id))
        .Select(id => (ShowId: id, Season: OpenSeason(latestAired[id])))
        .Where(c => !called.Contains(c))
        .Select(c => new CallDto(c.ShowId, shows[c.ShowId].Title, shows[c.ShowId].PosterUrl, c.Season, 0, null, null, "open", null,
            premieres.GetValueOrDefault((c.ShowId, c.Season))))
        .OrderBy(c => c.PremieresAtUtc is null).ThenBy(c => c.PremieresAtUtc).ThenByDescending(c => shows[c.ShowId].Popularity)
        .Take(MaxSuggestions)
        .ToList();

    /// <summary>
    /// The rating a season's calls are scored against: the average provider rating of its aired regular episodes, as
    /// the season stats and verdict compute it. Null while its calls wait: the season isn't over, or it has fewer than
    /// <see cref="SeasonSummary.MinRatedEpisodes"/> rated episodes. Over means the season verdict called it (see
    /// <see cref="SeasonVerdictInsight"/>), a later season has aired, or the show has ended.
    /// </summary>
    /// <param name="verdictSeason">The season the show's verdict is about; null when it has none.</param>
    /// <param name="airedRegular">The show's aired regular episodes, any season.</param>
    internal static double? SeasonScore(int seasonNumber, int? verdictSeason, bool showEnded,
        IEnumerable<(int SeasonNumber, double? ExternalRating)> airedRegular)
    {
        var aired = airedRegular.ToList();
        var over = verdictSeason == seasonNumber
            || aired.Any(e => e.SeasonNumber > seasonNumber)
            || showEnded;
        var ratings = aired.Where(e => e.SeasonNumber == seasonNumber && e.ExternalRating is not null)
            .Select(e => e.ExternalRating!.Value).ToList();
        if (!over || ratings.Count < SeasonSummary.MinRatedEpisodes)
        {
            return null;
        }

        return Math.Round(ratings.Average(), 2);
    }

    /// <summary>
    /// Whether a scored call beat the model's forecast: nearer the actual rating (to two decimals); null when it isn't
    /// scored, had no forecast, or they tied.
    /// </summary>
    internal static bool? Beat(double rating, double? model, double? actual)
    {
        if (actual is not { } scored || model is not { } forecast)
        {
            return null;
        }
        var mine = Math.Round(Math.Abs(rating - scored), 2);
        var theirs = Math.Round(Math.Abs(forecast - scored), 2);
        return mine == theirs ? null : mine < theirs;
    }

    /// <summary>
    /// Where a call stands: "scored" once the season's actual rating is in, "airing" from its premiere, else "open".
    /// </summary>
    internal static string State(double? actual, DateTimeOffset? premieres, DateTimeOffset now) =>
        actual is not null ? "scored" : premieres is { } p && p <= now ? "airing" : "open";

    /// <summary>
    /// The viewer's record over their scored calls, against the model's forecasts where there was one.
    /// </summary>
    internal static CallRecordDto Record(IReadOnlyCollection<(double Rating, double? ModelRating, double? Actual)> calls)
    {
        var scored = calls.Where(c => c.Actual is not null).ToList();
        var withModel = scored.Where(c => c.ModelRating is not null).ToList();
        return new CallRecordDto(
            scored.Count,
            scored.Count > 0 ? Math.Round(scored.Average(c => Math.Abs(c.Rating - c.Actual!.Value)), 2) : null,
            withModel.Count > 0 ? Math.Round(withModel.Average(c => Math.Abs(c.ModelRating!.Value - c.Actual!.Value)), 2) : null,
            withModel.Count(c => Beat(c.Rating, c.ModelRating, c.Actual) == true),
            withModel.Count(c => Beat(c.Rating, c.ModelRating, c.Actual) == false));
    }

    /// <summary>
    /// The calls in the order they're shown: airing, then open, then scored; soonest premiere first within each.
    /// </summary>
    internal static List<CallDto> Ordered(IEnumerable<CallDto> calls) => calls
        .OrderBy(c => c.State switch { "airing" => 0, "open" => 1, _ => 2 })
        .ThenBy(c => c.PremieresAtUtc ?? DateTimeOffset.MaxValue)
        .ToList();

    /// <summary>
    /// What everyone called a season, once <see cref="InsightRules.MinUsersToShow"/> have; null before.
    /// </summary>
    internal static CrowdCallDto? Crowd(int callers, double average) =>
        callers >= InsightRules.MinUsersToShow ? new CrowdCallDto(Math.Round(average, 1), callers) : null;
}
