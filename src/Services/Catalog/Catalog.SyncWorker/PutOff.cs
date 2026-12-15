using System.Net;

namespace Catalog.SyncWorker;

/// <summary>
/// A show a lookup service failed on, put off: the jobs that ask about the most popular shows first (JustWatch, TMDB)
/// would otherwise start every round with the same failing show. The show is marked as asked about at a time that
/// makes it due again <see cref="RetryAfter"/> from now, and keeps what it has.
/// </summary>
internal static class PutOff
{
    public static readonly TimeSpan RetryAfter = TimeSpan.FromDays(1);

    /// <summary>
    /// Whether a failure is about the show asked about: the service turned this request down (a 4xx). Anything else
    /// (a 5xx, a timeout, no connection, an answer that can't be read) may be the service being down, and neither
    /// "slow down" (429) nor a request that timed out (408) is about the show: those only end the round, or an outage
    /// would put off the most popular shows one by one. A show that alone keeps failing so is found by
    /// <see cref="StuckShows{TKey}"/>. A refused token is the caller's to leave out.
    /// </summary>
    public static bool IsTheShows(Exception ex) => ex is HttpRequestException
    {
        StatusCode: >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError and not (HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout)
    };

    /// <summary>
    /// The "asked about at" time to store, for answers kept <paramref name="keptFor"/> (a day at least).
    /// </summary>
    public static DateTime CheckedAt(DateTime nowUtc, TimeSpan keptFor) => nowUtc - keptFor + RetryAfter;

    /// <summary>
    /// How long to wait after a round: the usual time, doubled for each failed round before this one in a row, an
    /// hour at most. A service that is down, or a show it fails on with nothing else to ask about, is then tried a
    /// couple of dozen times a day, not every minute.
    /// </summary>
    public static TimeSpan WaitAfter(TimeSpan round, int failedRounds) =>
        failedRounds <= 1 ? round : TimeSpan.FromTicks(Math.Min(LongestWait.Ticks, round.Ticks << Math.Min(failedRounds - 1, 16)));

    private static readonly TimeSpan LongestWait = TimeSpan.FromHours(1);
}

/// <summary>
/// The shows a service keeps failing on in a way that says nothing about them (a 5xx, a timeout): which of them are
/// the service's trouble with that one show, and not the service being down. A show a round has ended at
/// <see cref="Rounds"/> times running is set aside: asked about last. If it fails again in a round where the service
/// answered for another show, the trouble is the show's, and it is put off like any other failing show. While the
/// service answers for nothing, nothing is put off. Kept in memory: a restart starts counting again.
/// </summary>
/// <typeparam name="TKey">What is asked about: a show, or a show in a country.</typeparam>
internal sealed class StuckShows<TKey> where TKey : notnull
{
    public const int Rounds = 3;

    private readonly Dictionary<TKey, int> failed = [];
    private bool answered;

    /// <summary>
    /// Starts a round: its shows in the order to ask about them, as given, with those set aside last.
    /// </summary>
    public List<T> InOrder<T>(IEnumerable<T> due, Func<T, TKey> keyOf)
    {
        answered = false;
        return [.. due.OrderBy(d => IsSetAside(keyOf(d)))];
    }

    /// <summary>
    /// The service answered for the show.
    /// </summary>
    public void Answered(TKey show)
    {
        answered = true;
        failed.Remove(show);
    }

    /// <summary>
    /// Counts a failure that isn't about the show; whether it has turned out to be the show's after all, and is to be
    /// put off.
    /// </summary>
    public bool Failed(TKey show)
    {
        if (IsSetAside(show) && answered)
        {
            failed.Remove(show);
            return true;
        }
        failed[show] = failed.GetValueOrDefault(show) + 1;
        return false;
    }

    private bool IsSetAside(TKey show) => failed.GetValueOrDefault(show) >= Rounds;
}
