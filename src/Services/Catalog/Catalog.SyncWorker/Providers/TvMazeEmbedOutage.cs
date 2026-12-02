namespace Catalog.SyncWorker.Providers;

/// <summary>
/// Remembers that TVmaze's embedded show requests are failing, so imports use the separate requests for
/// <see cref="Duration"/> instead of each first waiting out the retries of a request that's going to fail.
/// </summary>
public sealed class TvMazeEmbedOutage(TimeProvider time)
{
    public static readonly TimeSpan Duration = TimeSpan.FromMinutes(15);

    private long _untilTicks;

    public DateTimeOffset Until => new(Interlocked.Read(ref _untilTicks), TimeSpan.Zero);

    public bool IsActive => time.GetUtcNow() < Until;

    public void Report() => Interlocked.Exchange(ref _untilTicks, (time.GetUtcNow() + Duration).UtcTicks);
}
