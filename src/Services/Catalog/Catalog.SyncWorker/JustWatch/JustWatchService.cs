using Catalog.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Catalog.SyncWorker.JustWatch;

/// <summary>
/// Where to watch, from JustWatch. Each round asks about the most popular shows not asked about within
/// <see cref="JustWatchOptions.RefreshDays"/>, country by country, and replaces that country's where-to-watch rows
/// with JustWatch's.
/// <list type="bullet">
/// <item><b>Off without a token.</b> The catalog's own guess (the provider's network or web channel) stays as it is.</item>
/// <item><b>Which show:</b> by IMDb id when the provider gave one; else by title and premiere year, taken only when
/// the title and year that come back are the show's.</item>
/// <item><b>Known to JustWatch:</b> the country's rows are JustWatch's alone, even when it lists nothing there: the
/// show isn't streaming in that country, and the catalog's guess is dropped.</item>
/// <item><b>Not known:</b> JustWatch's rows for the country go, and the catalog's guess returns on the show's next refresh.</item>
/// <item><b>Gently:</b> one request at a time at <see cref="JustWatchOptions.RequestsPerMinute"/>; a failure ends the
/// round, and a refused token stops the asking for <see cref="RefusedWait"/>.</item>
/// <item><b>A show that fails</b> keeps what it has for the country and is put off for <see cref="PutOff.RetryAfter"/>, so
/// the next round starts with other shows: one show JustWatch can't answer for doesn't hold up the rest.</item>
/// </list>
/// </summary>
public sealed partial class JustWatchService(IServiceScopeFactory scopeFactory, JustWatchClient client, IOptions<JustWatchOptions> options,
    IConfiguration configuration, TimeProvider time, ILogger<JustWatchService> logger) : BackgroundService
{
    private const int Batch = 25;
    private static readonly TimeSpan FirstDelay = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Round = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RefusedWait = TimeSpan.FromHours(1);
    private static readonly TimeSpan ReferenceFor = TimeSpan.FromDays(1);

    // JustWatch's countries and each locale's services, kept for a day. Only this service's loop touches them.
    private IReadOnlyList<JustWatchCountry> _countries = [];
    private readonly Dictionary<string, IReadOnlyDictionary<long, string>> _providers = [];
    private DateTimeOffset _referenceAt;
    private readonly StuckShows<(Guid Show, string Region)> _stuck = new();
    private int _failedRounds;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(options.Value.Token))
        {
            TurnedOff(logger);
            return;
        }
        var regions = Regions();
        var regionList = string.Join(", ", regions);
        TurnedOn(logger, regionList);
        await Task.Delay(FirstDelay, time, stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = Round;
            try
            {
                Exception? failure = null;
                foreach (var region in regions)
                {
                    try
                    {
                        await AskAsync(region, stoppingToken);
                    }
                    // One country's trouble doesn't cost the others their turn. Not only "not an
                    // OperationCanceledException": a request that times out is a TaskCanceledException too, and one
                    // escaping here would stop the whole service.
                    catch (Exception ex) when (ex is not JustWatchRefusedException && !stoppingToken.IsCancellationRequested)
                    {
                        failure = ex;
                    }
                }
                _failedRounds = failure is null ? 0 : _failedRounds + 1;
                if (failure is not null)
                {
                    wait = PutOff.WaitAfter(Round, _failedRounds);
                    RoundFailed(logger, failure, wait);
                }
            }
            catch (JustWatchRefusedException ex)
            {
                wait = RefusedWait;
                Refused(logger, ex.Message, wait);
            }
            await Task.Delay(wait, time, stoppingToken);
        }
    }

    private List<string> Regions()
    {
        var own = options.Value.Regions;
        var regions = own.Count > 0 ? own : configuration.GetSection("TvMaze:WatchRegions").Get<List<string>>() ?? ["US", "GB", "ZA"];
        return regions.Where(r => r is { Length: 2 }).Select(r => r.ToUpperInvariant()).Distinct().ToList();
    }

    /// <summary>
    /// Asks about one batch of shows in one country.
    /// </summary>
    private async Task AskAsync(string region, CancellationToken ct)
    {
        if (time.GetUtcNow() - _referenceAt > ReferenceFor)
        {
            _countries = await client.CountriesAsync(ct);
            _providers.Clear();
            _referenceAt = time.GetUtcNow();
        }
        if (JustWatchMapping.LocaleFor(region, _countries) is not { } locale)
        {
            return;
        }
        if (!_providers.TryGetValue(locale, out var providers))
        {
            providers = (await client.ProvidersAsync(locale, ct)).Where(p => p.ClearName is not null)
                .GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First().ClearName!);
            _providers[locale] = providers;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CatalogContext>();
        var keptFor = TimeSpan.FromDays(Math.Max(1, options.Value.RefreshDays));
        var staleBefore = time.GetUtcNow().UtcDateTime - keptFor;
        var due = await db.Shows.AsNoTracking()
            .Where(s => !db.JustWatchListings.Any(l => l.ShowId == s.Id && l.Region == region && l.CheckedAtUtc >= staleBefore))
            .OrderByDescending(s => s.Popularity)
            .Select(s => new { s.Id, s.Title, s.ImdbId, s.FirstAirDate })
            .Take(Batch)
            .ToListAsync(ct);

        var pause = TimeSpan.FromMinutes(1.0 / Math.Clamp(options.Value.RequestsPerMinute, 1, 600));
        var found = 0;
        foreach (var show in _stuck.InOrder(due, s => (s.Id, region)))
        {
            JustWatchTitle? title = null;
            try
            {
                if (show.ImdbId is { Length: > 0 } imdb)
                {
                    title = await client.ShowByImdbAsync(locale, imdb, ct);
                }
                else if (show.FirstAirDate is { } premiered
                         && await client.ShowByTitleAsync(locale, show.Title, premiered.Year, ct) is { } byTitle
                         && JustWatchMapping.IsSameShow(byTitle, show.Title, premiered.Year))
                {
                    title = byTitle;
                }
            }
            catch (Exception ex) when (ex is not JustWatchRefusedException && !ct.IsCancellationRequested)
            {
                if (PutOff.IsTheShows(ex) || _stuck.Failed((show.Id, region)))
                {
                    await PutOffAsync(db, show.Id, region, PutOff.CheckedAt(time.GetUtcNow().UtcDateTime, keptFor), ct);
                }
                throw;
            }
            await ApplyAsync(db, show.Id, region, title is null ? null : JustWatchMapping.Options(title, providers),
                title is null ? null : JustWatchMapping.PathOf(title), time.GetUtcNow().UtcDateTime, ct);
            _stuck.Answered((show.Id, region));
            found += title is null ? 0 : 1;
            await Task.Delay(pause, time, ct);
        }
        if (due.Count > 0)
        {
            RegionAsked(logger, due.Count, region, found);
        }
    }

    /// <summary>
    /// Stores one answer: the listing, and the country's where-to-watch rows. <paramref name="offers"/> is null when
    /// JustWatch doesn't know the show.
    /// </summary>
    internal static async Task ApplyAsync(CatalogContext db, Guid showId, string region, IReadOnlyList<JustWatchOption>? offers, string? path,
        DateTime nowUtc, CancellationToken ct)
    {
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var listing = await ListingAsync(db, showId, region, ct);
            (listing.Found, listing.Path, listing.CheckedAtUtc) = (offers is not null, path, nowUtc);

            // Known: every row of the country goes, the catalog's guess included. Unknown: only JustWatch's own.
            await db.WatchProviders
                .Where(w => w.ShowId == showId && w.Region == region && (offers != null || w.Source == WatchSource.JustWatch))
                .ExecuteDeleteAsync(ct);
            db.WatchProviders.AddRange((offers ?? []).Select(o => new WatchProvider
            {
                Id = Guid.CreateVersion7(),
                ShowId = showId,
                Region = region,
                ProviderName = o.ProviderName,
                Type = o.Type,
                Url = o.Url,
                Source = WatchSource.JustWatch
            }));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        });
    }

    /// <summary>
    /// Marks a show JustWatch failed on as asked about in the country at <paramref name="checkedAt"/>
    /// (<see cref="PutOff.CheckedAt"/>). Its listing and where-to-watch rows stay as they are.
    /// </summary>
    private static async Task PutOffAsync(CatalogContext db, Guid showId, string region, DateTime checkedAt, CancellationToken ct)
    {
        if (await db.JustWatchListings.Where(l => l.ShowId == showId && l.Region == region).ExecuteUpdateAsync(l => l.SetProperty(x => x.CheckedAtUtc, checkedAt), ct) == 0)
        {
            db.JustWatchListings.Add(new JustWatchListing { ShowId = showId, Region = region, CheckedAtUtc = checkedAt });
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>
    /// The show's listing in the country, tracked; a new one when it has none yet.
    /// </summary>
    private static async Task<JustWatchListing> ListingAsync(CatalogContext db, Guid showId, string region, CancellationToken ct)
    {
        var listing = await db.JustWatchListings.FirstOrDefaultAsync(l => l.ShowId == showId && l.Region == region, ct);
        if (listing is null)
        {
            listing = new JustWatchListing { ShowId = showId, Region = region };
            db.JustWatchListings.Add(listing);
        }
        return listing;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "JustWatch: off, since there is no partner token (JustWatch:Token)")]
    private static partial void TurnedOff(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "JustWatch: on for {Regions}")]
    private static partial void TurnedOn(ILogger logger, string regions);

    [LoggerMessage(Level = LogLevel.Error, Message = "JustWatch: {Reason} Check JustWatch:Token; trying again in {Wait}")]
    private static partial void Refused(ILogger logger, string reason, TimeSpan wait);

    [LoggerMessage(Level = LogLevel.Warning, Message = "JustWatch: the round failed; trying again in {Round}")]
    private static partial void RoundFailed(ILogger logger, Exception exception, TimeSpan round);

    [LoggerMessage(Level = LogLevel.Information, Message = "JustWatch: asked about {Shows} shows in {Region}; it knows {Found}")]
    private static partial void RegionAsked(ILogger logger, int shows, string region, int found);
}
