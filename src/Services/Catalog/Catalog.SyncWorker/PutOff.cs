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
    /// Whether a failure is about the show asked about. The worker stopping isn't, nor is "slow down" (429), which is
    /// about the asking; a refused token is the caller's to leave out.
    /// </summary>
    public static bool IsTheShows(Exception ex, CancellationToken ct) =>
        ex is not HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } && !ct.IsCancellationRequested;

    /// <summary>
    /// The "asked about at" time to store, for answers kept <paramref name="keptFor"/> (a day at least).
    /// </summary>
    public static DateTime CheckedAt(DateTime nowUtc, TimeSpan keptFor) => nowUtc - keptFor + RetryAfter;
}
