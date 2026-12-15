using System.Net;
using System.Text.Json;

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
    /// Whether a failure is about the show asked about: the service turned this request down (a 4xx), or answered
    /// with something that can't be read. A service that is down, slow or unreachable (a 5xx, a timeout, no
    /// connection) says nothing about the show, and neither does "slow down" (429) or a request that timed out (408):
    /// those only end the round, or an outage would put off the most popular shows one by one. A refused token is
    /// the caller's to leave out.
    /// </summary>
    public static bool IsTheShows(Exception ex) => ex switch
    {
        JsonException => true,
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout } => false,
        HttpRequestException { StatusCode: >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError } => true,
        _ => false,
    };

    /// <summary>
    /// The "asked about at" time to store, for answers kept <paramref name="keptFor"/> (a day at least).
    /// </summary>
    public static DateTime CheckedAt(DateTime nowUtc, TimeSpan keptFor) => nowUtc - keptFor + RetryAfter;
}
