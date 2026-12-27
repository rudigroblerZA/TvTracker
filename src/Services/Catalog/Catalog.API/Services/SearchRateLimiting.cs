using System.Threading.RateLimiting;

namespace Catalog.API.Services;

/// <summary>
/// Limits for <see cref="SearchRateLimiting"/>; bound from the "SearchRateLimit" configuration section.
/// </summary>
public sealed class SearchRateLimitOptions
{
    /// <summary>
    /// Searches a signed-in user, or one client IP (from the mobile gateway or the web app), may make in a burst.
    /// </summary>
    public int PerClientBurst { get; set; } = 20;

    /// <summary>
    /// Searches per minute a signed-in user or client IP gets back after a burst.
    /// </summary>
    public int PerClientPerMinute { get; set; } = 30;

    /// <summary>
    /// Burst for callers that send neither a token nor X-Forwarded-For: other services rather than people (the web app
    /// forwards each browser's address). Shared by those callers, so it's larger.
    /// </summary>
    public int SharedBurst { get; set; } = 200;

    public int SharedPerMinute { get; set; } = 300;

    /// <summary>
    /// Title suggestions (<see cref="SearchRateLimiting.SuggestPolicy"/>) a signed-in user or client IP may ask for in
    /// a burst. A box that suggests as you type asks after each pause in typing, four times a second at most, so the
    /// allowance is several times search's: fast typing never reaches it.
    /// </summary>
    public int SuggestPerClientBurst { get; set; } = 60;

    /// <summary>
    /// Suggestions per minute a signed-in user or client IP gets back after a burst: five a second.
    /// </summary>
    public int SuggestPerClientPerMinute { get; set; } = 300;

    /// <summary>
    /// Suggestions callers with neither a token nor X-Forwarded-For share, as <see cref="SharedBurst"/>.
    /// </summary>
    public int SuggestSharedBurst { get; set; } = 600;

    public int SuggestSharedPerMinute { get; set; } = 3000;

    /// <summary>
    /// New search terms per minute, across all callers, that may be sent to the sync worker for import.
    /// </summary>
    public int ImportsPerMinute { get; set; } = 30;
}

/// <summary>
/// Rate limiting for the search endpoint (and Catalog's other costly reads), with callers told apart as every limit is
/// (<see cref="ClientRateLimiting.PartitionKey"/>): over the limit, 429 with Retry-After. Services share a larger bucket.
/// Title suggestions have a policy of their own (<see cref="SuggestPolicy"/>), counted apart from searches and more
/// generous, as they're asked for while someone types.
/// </summary>
public static class SearchRateLimiting
{
    public const string Policy = "search";
    public const string SuggestPolicy = "suggest";

    public static IServiceCollection AddSearchRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection("SearchRateLimit").Get<SearchRateLimitOptions>() ?? new SearchRateLimitOptions();
        services.AddSingleton(new SearchImportLimiter(options.ImportsPerMinute));
        services.AddRateLimiter(limiter => limiter.AddPolicy(Policy, context =>
        {
            var (key, shared) = ClientRateLimiting.PartitionKey(context);
            return shared
                ? ClientRateLimiting.Bucket(key, options.SharedBurst, options.SharedPerMinute)
                : ClientRateLimiting.Bucket(key, options.PerClientBurst, options.PerClientPerMinute);
        }));
        services.AddRateLimiter(limiter => limiter.AddPolicy(SuggestPolicy, context =>
        {
            var (key, shared) = ClientRateLimiting.PartitionKey(context);
            return shared
                ? ClientRateLimiting.Bucket($"suggest:{key}", options.SuggestSharedBurst, options.SuggestSharedPerMinute)
                : ClientRateLimiting.Bucket($"suggest:{key}", options.SuggestPerClientBurst, options.SuggestPerClientPerMinute);
        }));
        return services;
    }
}

/// <summary>
/// Caps how many new search terms per minute go to the sync worker for import, across all callers, so the
/// TVmaze imports (provider calls, writes and catalog events) stay bounded however callers are partitioned.
/// Over the cap, search answers from the catalog as it is.
/// </summary>
public sealed class SearchImportLimiter(int importsPerMinute) : IDisposable
{
    private readonly TokenBucketRateLimiter _limiter = new(new TokenBucketRateLimiterOptions
    {
        TokenLimit = Math.Max(1, importsPerMinute),
        TokensPerPeriod = Math.Max(1, importsPerMinute / 6),
        ReplenishmentPeriod = TimeSpan.FromSeconds(10),
        QueueLimit = 0,
        AutoReplenishment = true
    });

    public bool TryAcquire()
    {
        using var lease = _limiter.AttemptAcquire();
        return lease.IsAcquired;
    }

    public void Dispose() => _limiter.Dispose();
}
