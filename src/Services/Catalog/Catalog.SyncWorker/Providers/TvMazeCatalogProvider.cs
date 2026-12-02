using System.Globalization;
using System.Net;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Catalog.Data;
using Microsoft.Extensions.Options;
using TvTracker.IntegrationEvents;

namespace Catalog.SyncWorker.Providers;

/// <summary>
/// Catalog data from TVmaze (https://www.tvmaze.com/api), a free API licensed under CC BY-SA:
/// credit TVmaze wherever its data is shown. Rate limit is 20 calls every 10 seconds per IP;
/// <see cref="TvMazeRateLimitHandler"/> keeps requests under it and the standard resilience handler retries 429s.
/// TVmaze has no keywords or similar-show lists, so those stay empty; recommendations fall back to genres and cast.
/// </summary>
public sealed partial class TvMazeCatalogProvider(
    HttpClient http, IOptions<TvMazeOptions> options, TvMazeEmbedOutage embedOutage, TimeProvider time, ILogger<TvMazeCatalogProvider> logger)
    : ICatalogProvider
{
    private readonly TvMazeOptions _options = options.Value;

    public string Name => CatalogSources.TvMaze;

    public async Task<IReadOnlyList<string>> GetFeaturedShowIdsAsync(CancellationToken cancellationToken = default)
    {
        var airing = new List<TvMazeShow>();

        foreach (var country in _options.FeaturedCountries)
        {
            var schedule = await http.GetFromJsonAsync<List<TvMazeScheduleItem>>($"schedule?country={country}", cancellationToken) ?? [];
            airing.AddRange(schedule.Select(i => i.Show).OfType<TvMazeShow>());
        }

        var web = await http.GetFromJsonAsync<List<TvMazeScheduleItem>>("schedule/web", cancellationToken) ?? [];
        airing.AddRange(web.Select(i => i.Embedded?.Show).OfType<TvMazeShow>());

        return airing
            .Where(s => s.Type is null || !_options.ExcludedFeaturedTypes.Contains(s.Type, StringComparer.OrdinalIgnoreCase))
            .Where(s => _options.ExcludeFeaturedAiringDaysPerWeek <= 0 || (s.Schedule?.Days.Count ?? 0) < _options.ExcludeFeaturedAiringDaysPerWeek)
            .DistinctBy(s => s.Id)
            .OrderByDescending(s => s.Weight)
            .Take(_options.FeaturedCount)
            .Select(s => s.Id.ToString(CultureInfo.InvariantCulture))
            .ToList();
    }

    /// <summary>
    /// TVmaze has no "most popular" list, so this reads its whole show index (about 380 pages of 250, ordered by id;
    /// a few minutes under the rate limit) and ranks by weight, TVmaze's popularity score, then rating.
    /// </summary>
    public async Task<IReadOnlyList<string>> GetPopularShowIdsAsync(int count, Action<int>? onPage = null, CancellationToken cancellationToken = default)
    {
        var shows = new List<TvMazeShow>();
        for (var page = 0; ; page++)
        {
            using var response = await http.GetAsync($"shows?page={page}", cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                break; // Past the last page.
            }

            response.EnsureSuccessStatusCode();
            var items = await response.Content.ReadFromJsonAsync<List<TvMazeShow>>(cancellationToken) ?? [];
            if (items.Count == 0)
            {
                break;
            }

            shows.AddRange(items);
            onPage?.Invoke(page + 1);
        }

        return shows
            .OrderByDescending(s => s.Weight)
            .ThenByDescending(s => s.Rating?.Average ?? 0)
            .Take(count)
            .Select(s => s.Id.ToString(CultureInfo.InvariantCulture))
            .ToList();
    }

    public async Task<IReadOnlyList<string>> SearchShowIdsAsync(string query, int limit, CancellationToken cancellationToken = default)
    {
        // Returns up to 10 shows, best match first.
        var results = await http.GetFromJsonAsync<List<TvMazeSearchResult>>(
            $"search/shows?q={Uri.EscapeDataString(query)}", cancellationToken) ?? [];

        return results
            .Select(r => r.Show)
            .OfType<TvMazeShow>()
            .Take(limit)
            .Select(s => s.Id.ToString(CultureInfo.InvariantCulture))
            .ToList();
    }

    public Task<IReadOnlyDictionary<string, DateTimeOffset>?> GetChangedShowsAsync(TimeSpan within, CancellationToken cancellationToken = default) =>
        ChangedAsync("shows", within, cancellationToken);

    public Task<IReadOnlyDictionary<string, DateTimeOffset>?> GetChangedPeopleAsync(TimeSpan within, CancellationToken cancellationToken = default) =>
        ChangedAsync("people", within, cancellationToken);

    /// <summary>
    /// TVmaze's update lists (<c>/updates/shows</c>, <c>/updates/people</c>): every id changed in the last day, week or
    /// month with a Unix time, in one call (about 31 KB of shows and 125 KB of people for a week).
    /// </summary>
    private async Task<IReadOnlyDictionary<string, DateTimeOffset>?> ChangedAsync(string kind, TimeSpan within, CancellationToken cancellationToken)
    {
        if (UpdatesSince(within) is not { } since)
        {
            return null;
        }
        var changed = await http.GetFromJsonAsync<Dictionary<string, long>>($"updates/{kind}?since={since}", cancellationToken) ?? [];
        return changed.ToDictionary(c => c.Key, c => DateTimeOffset.FromUnixTimeSeconds(c.Value));
    }

    /// <summary>
    /// The shortest of TVmaze's update windows (day, week, month) that covers <paramref name="within"/>; null past a month.
    /// </summary>
    internal static string? UpdatesSince(TimeSpan within) =>
        within <= TimeSpan.FromDays(1) ? "day" : within <= TimeSpan.FromDays(7) ? "week" : within <= TimeSpan.FromDays(30) ? "month" : null;

    public Task<string?> LookUpShowByTvdbAsync(string tvdbId, CancellationToken cancellationToken = default) =>
        LookUpAsync("thetvdb", tvdbId, cancellationToken);

    public Task<string?> LookUpShowByImdbAsync(string imdbId, CancellationToken cancellationToken = default) =>
        LookUpAsync("imdb", imdbId, cancellationToken);

    private async Task<string?> LookUpAsync(string key, string id, CancellationToken cancellationToken)
    {
        // TVmaze answers with a redirect to the show (followed by the client) or 404 when it has no show with that id.
        using var response = await http.GetAsync($"lookup/shows?{key}={Uri.EscapeDataString(id)}", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        response.EnsureSuccessStatusCode();
        var show = await response.Content.ReadFromJsonAsync<TvMazeShow>(cancellationToken);
        return show is { Id: > 0 } ? show.Id.ToString(CultureInfo.InvariantCulture) : null;
    }

    public async Task<IReadOnlyList<ProviderShowSummary>> SearchShowsAsync(string query, CancellationToken cancellationToken = default)
    {
        // Up to 10 shows, best match first.
        var results = await http.GetFromJsonAsync<List<TvMazeSearchResult>>(
            $"search/shows?q={Uri.EscapeDataString(query)}", cancellationToken) ?? [];
        return results
            .Select(r => r.Show)
            .OfType<TvMazeShow>()
            .Select(show =>
            {
                var channel = show.Network ?? show.WebChannel;
                return new ProviderShowSummary(
                    show.Id.ToString(CultureInfo.InvariantCulture),
                    Truncate(show.Name ?? $"Show {show.Id}", 256),
                    show.Image?.Medium ?? show.Image?.Original,
                    show.Premiered,
                    show.Ended,
                    channel?.Name is { } network ? Truncate(network, 128) : null,
                    channel?.Country?.Code,
                    show.Language is { } language ? Truncate(language, 64) : null,
                    show.Type?.ToLowerInvariant() is { } type ? Truncate(type, 32) : null,
                    show.Weight,
                    show.Rating?.Average);
            })
            .ToList();
    }

    public async Task<ProviderShow?> GetShowAsync(string externalId, CancellationToken cancellationToken = default)
    {
        // In parallel with the show, so the extra call costs a request's worth of rate limit, not of time.
        var creatives = GetCreativesAsync(externalId, cancellationToken);

        var show = embedOutage.IsActive
            ? await GetShowInPartsAsync(externalId, cancellationToken)
            : await GetShowEmbeddedAsync(externalId, cancellationToken);
        if (show is null)
        {
            return null;
        }

        return Map(show) with { Creatives = await creatives };
    }

    /// <summary>
    /// The show with its episodes, seasons, cast and images in one call. If TVmaze fails it (5xx, after the standard
    /// retries), its embedded requests are likely failing for every show; switch to the separate requests for a while.
    /// </summary>
    private async Task<TvMazeShow?> GetShowEmbeddedAsync(string externalId, CancellationToken cancellationToken)
    {
        try
        {
            return await GetShowPartAsync(
                $"shows/{Uri.EscapeDataString(externalId)}?embed[]=episodes&embed[]=seasons&embed[]=cast&embed[]=images", externalId, cancellationToken);
        }
        catch (HttpRequestException ex) when ((int?)ex.StatusCode >= 500)
        {
            embedOutage.Report();
            EmbedsFailed(logger, ex,
                externalId, (int?)ex.StatusCode, embedOutage.Until);
            return await GetShowInPartsAsync(externalId, cancellationToken);
        }
    }

    /// <summary>
    /// The same data from five requests in parallel (show, episodes, seasons, cast, images): they kept working while
    /// TVmaze's embedded requests failed. Each is retried like any other. The show, episodes and seasons are needed (if
    /// one still fails, so does the import); cast and images aren't: during the outage they failed consistently for
    /// some shows, which then import without them and keep what they had on a refresh.
    /// </summary>
    private async Task<TvMazeShow?> GetShowInPartsAsync(string externalId, CancellationToken cancellationToken)
    {
        var id = Uri.EscapeDataString(externalId);
        var episodes = http.GetFromJsonAsync<List<TvMazeEpisode>>($"shows/{id}/episodes", cancellationToken);
        var seasons = http.GetFromJsonAsync<List<TvMazeSeason>>($"shows/{id}/seasons", cancellationToken);
        var cast = http.GetFromJsonAsync<List<TvMazeCastCredit>>($"shows/{id}/cast", cancellationToken);
        var images = http.GetFromJsonAsync<List<TvMazeShowImage>>($"shows/{id}/images", cancellationToken);

        var show = await GetShowPartAsync($"shows/{id}", externalId, cancellationToken);
        if (show is null)
        {
            // Unknown show: the other requests 404 too; observe them so their failures aren't left unobserved.
            await Task.WhenAll(episodes, seasons, cast, images).ContinueWith(_ => { }, TaskScheduler.Default);
            return null;
        }

        return show with
        {
            Embedded = new TvMazeEmbedded
            {
                Episodes = await episodes ?? [],
                Seasons = await seasons ?? [],
                Cast = await OptionalAsync(cast, "cast", externalId) ?? [],
                Images = await OptionalAsync(images, "images", externalId) ?? [],
                CastMissing = cast.IsFaulted,
                ImagesMissing = images.IsFaulted
            }
        };
    }

    /// <summary>
    /// The part, or null (logged) when TVmaze failed it with a server error.
    /// </summary>
    private async Task<T?> OptionalAsync<T>(Task<T?> part, string name, string externalId) where T : class
    {
        try
        {
            return await part;
        }
        catch (HttpRequestException ex) when ((int?)ex.StatusCode >= 500)
        {
            PartFailed(logger, name, externalId, (int?)ex.StatusCode);
            return null;
        }
    }

    /// <summary>
    /// The show at <paramref name="url"/>, or null when TVmaze doesn't have it.
    /// </summary>
    private async Task<TvMazeShow?> GetShowPartAsync(string url, string externalId, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(url, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        var show = await response.Content.ReadFromJsonAsync<TvMazeShow>(cancellationToken);
        if (show is null)
        {
            EmptyBody(logger, externalId);
        }
        return show;
    }

    /// <summary>
    /// The show's crew, in a call of its own: TVmaze's crew embed can fail (502) for shows whose other embeds work,
    /// and a show shouldn't fail to import over it. Null when the call fails, so the creatives are filled in later.
    /// </summary>
    private async Task<List<ProviderCreative>?> GetCreativesAsync(string externalId, CancellationToken cancellationToken)
    {
        try
        {
            var crew = await http.GetFromJsonAsync<List<TvMazeCrewCredit>>($"shows/{Uri.EscapeDataString(externalId)}/crew", cancellationToken) ?? [];
            return Creatives(crew);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null; // No such show; GetShowAsync reports that.
        }
        catch (HttpRequestException ex)
        {
            CrewFailed(logger, ex, externalId);
            return null;
        }
    }

    /// <summary>
    /// The roles that say who made a show; TVmaze also lists writers, composers, casting and the like.
    /// </summary>
    internal static readonly string[] CreativeRoles = ["Creator", "Developer", "Executive Producer"];

    /// <summary>
    /// One call: the person's crew credits with each show embedded (for its name and popularity).
    /// </summary>
    public async Task<ProviderCareer?> GetCareerAsync(string personExternalId, CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync($"people/{Uri.EscapeDataString(personExternalId)}/crewcredits?embed=show", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        var credits = await response.Content.ReadFromJsonAsync<List<TvMazeCrewCareerCredit>>(cancellationToken) ?? [];
        var shows = credits.Where(c => c.Embedded?.Show is not null).ToList();
        if (shows.Count == 0)
        {
            return null;
        }

        int Count(params string[] types) => shows.Where(c => types.Contains(c.Type)).Select(c => c.Embedded!.Show!.Id).Distinct().Count();
        return new ProviderCareer(
            shows.Select(c => c.Embedded!.Show!.Id).Distinct().Count(),
            Count("Creator", "Developer"),
            Count("Executive Producer"),
            shows.Where(c => c.Type is not null && CreativeRoles.Contains(c.Type))
                .Select(c => c.Embedded!.Show!)
                .DistinctBy(s => s.Id)
                .OrderByDescending(s => s.Weight)
                .ThenByDescending(s => s.Rating?.Average ?? 0)
                .Take(10)
                .Select(s => Truncate(s.Name ?? $"Show {s.Id}", 256))
                .ToList(),
            shows.Where(c => c.Type is "Creator" or "Developer")
                .GroupBy(c => c.Embedded!.Show!.Id)
                .Select(g =>
                {
                    var show = g.First().Embedded!.Show!;
                    return new ProviderMadeShow(show.Id.ToString(CultureInfo.InvariantCulture), Truncate(show.Name ?? $"Show {show.Id}", 256),
                        show.Image?.Medium ?? show.Image?.Original, show.Premiered, show.Ended, MapStatus(show), show.Rating?.Average,
                        show.Weight, show.Type?.ToLowerInvariant(), g.Select(c => c.Type!).Distinct().Order().ToList());
                })
                .ToList());
    }

    /// <summary>
    /// One call: the person's cast credits with each show embedded. The character's name comes in the credit's link,
    /// without embedding it. A person playing several characters in one show has a credit for each; they're joined.
    /// </summary>
    public async Task<IReadOnlyList<ProviderActingRole>?> GetCastCreditsAsync(string personExternalId, CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync($"people/{Uri.EscapeDataString(personExternalId)}/castcredits?embed=show", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        var credits = await response.Content.ReadFromJsonAsync<List<TvMazeCastCareerCredit>>(cancellationToken) ?? [];
        return credits
            .Where(c => !c.Self && c.Embedded?.Show is not null)
            .GroupBy(c => c.Embedded!.Show!.Id)
            .Select(g =>
            {
                var show = g.First().Embedded!.Show!;
                var characters = g.Select(c => c.Links?.Character?.Name).OfType<string>().Distinct().ToList();
                return new ProviderActingRole(
                    show.Id.ToString(CultureInfo.InvariantCulture),
                    Truncate(show.Name ?? $"Show {show.Id}", 256),
                    show.Image?.Medium ?? show.Image?.Original,
                    MapStatus(show),
                    show.Premiered,
                    show.Weight,
                    show.Rating?.Average,
                    characters.Count == 0 ? null : Truncate(string.Join(" / ", characters), 512),
                    g.All(c => c.Voice));
            })
            .ToList();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "TVmaze failed show {ExternalId} with its embeds ({Status}); using separate requests until {Until}")]
    private static partial void EmbedsFailed(ILogger logger, Exception exception, string externalId, int? status, DateTimeOffset until);

    [LoggerMessage(Level = LogLevel.Warning, Message = "TVmaze failed the {Part} of show {ExternalId} ({Status}); importing without it")]
    private static partial void PartFailed(ILogger logger, string part, string externalId, int? status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "TVmaze returned an empty body for show {ExternalId}")]
    private static partial void EmptyBody(ILogger logger, string externalId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't get the crew of TVmaze show {ExternalId}; its creatives are filled in later")]
    private static partial void CrewFailed(ILogger logger, Exception exception, string externalId);
}
