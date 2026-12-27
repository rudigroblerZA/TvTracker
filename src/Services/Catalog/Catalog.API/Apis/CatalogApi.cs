using System.Security.Claims;
using Catalog.API.Services;
using Catalog.Data;
using Catalog.Search;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using TvTracker;
using TvTracker.IntegrationEvents;

namespace Catalog.API.Apis;

/// <summary>
/// Read-only catalog endpoints. Catalog data is public, so these don't require sign-in.
/// The sync worker writes the data and removes cache entries when shows change.
/// <list type="bullet">
/// <item><b>Here:</b> search and suggestions, the lists of shows (trending, by id, by genre) and the catalog's size.</item>
/// <item><b>Elsewhere:</b> a show, its seasons and episodes (<see cref="ShowDetailApi"/>), people
/// (<see cref="PeopleApi"/>), the schedule (<see cref="ScheduleApi"/>), and a file for each feature mapped below.</item>
/// </list>
/// </summary>
public static class CatalogApi
{
    public static RouteGroupBuilder MapCatalogApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1");

        api.MapGet("/shows", SearchShowsAsync).RequireRateLimiting(SearchRateLimiting.Policy);
        api.MapGet("/shows/trending", GetTrendingAsync);
        api.MapGet("/numbers", GetNumbersAsync);
        api.MapGet("/shows/batch", GetShowsByIdsAsync);
        api.MapGet("/shows/suggest", SuggestShowsAsync).RequireRateLimiting(SearchRateLimiting.SuggestPolicy);
        api.MapBlendApi();
        api.MapMixtapeApi();
        api.MapUniverseApi();
        api.MapMoodApi();
        api.MapHolidayApi();
        api.MapDegreesApi();
        api.MapTasteMatchApi();
        api.MapAfterwardsApi();
        api.MapQuotesApi();
        api.MapWhoSaidItApi();
        api.MapAtlasApi();
        api.MapEpisodeLengthsApi();
        api.MapSeasonGapsApi();
        api.MapCastAgesApi();
        api.MapCharacterNamesApi();
        api.MapTitleFormulasApi();
        api.MapEpisodeGridApi();
        api.MapBirthdaysApi();
        api.MapMilestonesApi();
        api.MapNamesakesApi();
        api.MapFarFromHomeApi();
        api.MapHistoryImportApi();
        api.MapOutboundApi();
        api.MapMakersApi();
        api.MapCharacterApi();
        api.MapCrossoverApi();
        api.MapShowDetailApi();
        api.MapPeopleApi();
        api.MapScheduleApi();
        api.MapGet("/genres", GetGenresAsync);
        api.MapGet("/genres/{genre}/shows", GetShowsByGenreAsync);
        api.MapNanogenreApi();

        return api;
    }

    /// <summary>
    /// Search, as <see cref="ShowSearch"/> does it: titles that contain the term, then titles spelled nearly like it,
    /// then shows similar in meaning. Genre, status, nanogenre and tags narrow what is searched.
    /// </summary>
    /// <param name="nanogenre">
    /// A nanogenre's slug (see <see cref="NanogenreApi"/>); public, like the rest of search. Ignored while the nanogenres
    /// flag is off for the caller, as the UI then has no way to show or clear it.
    /// </param>
    /// <param name="import">
    /// False searches the catalog as it is, without first asking the provider for matches it doesn't have: for callers
    /// that measure search (<c>tvtracker-import search-eval</c>) and mustn't change the catalog by doing so.
    /// </param>
    /// <param name="tags">
    /// Comma-separated tag keys from Analytics ("bingeable,fan-favorite"); shows must have all of them. Tags are part of
    /// Insights, which are for signed-in users, so filtering by them needs a token (401 without); the rest of search doesn't.
    /// </param>
    private static async Task<Results<Ok<PagedResult<ShowSummaryDto>>, UnauthorizedHttpResult>> SearchShowsAsync(
        ClaimsPrincipal user, CatalogContext db, CatalogImportClient importer, ShowSearch shows, CachedFlags features, string? search,
        string? genre, ShowStatus? status, string? tags = null, string? nanogenre = null, int page = 1, int pageSize = 20, bool import = true,
        CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(tags) && user.Identity?.IsAuthenticated != true)
        {
            return TypedResults.Unauthorized();
        }

        if (!string.IsNullOrWhiteSpace(nanogenre)
            && !await features.IsEnabledAsync(FeatureFlags.Nanogenres, FeatureFlags.ContextFor(user), ct))
        {
            nanogenre = null;
        }

        if (import && page <= 1 && !string.IsNullOrWhiteSpace(search))
        {
            // Pulls in matching shows the catalog doesn't have yet, so they appear in the results.
            await importer.ImportSearchMatchesAsync(search, ct);
        }

        return await QueryShowsAsync(db, shows, search, genre, status, page, pageSize, ct, tags, nanogenre);
    }

    /// <summary>
    /// Up to 8 catalog shows whose title contains the term, best match first, for suggesting as you type; when hardly
    /// any do, titles spelled nearly like it. Unlike search it doesn't import from the provider or match by meaning, so
    /// it's cheap enough for every keystroke; it is rate limited all the same (<see cref="SearchRateLimiting.SuggestPolicy"/>),
    /// and a term longer than any title (<see cref="ShowSearch.MaxSuggestTermLength"/>) gets no suggestions.
    /// </summary>
    private static async Task<List<ShowSummaryDto>> SuggestShowsAsync(CatalogContext db, string? q, CancellationToken ct) =>
        (await ShowSearch.SuggestAsync(db.Shows.AsNoTracking(), q, ct)).Select(s => s.ToSummary()).ToList();

    private static async Task<Ok<PagedResult<ShowSummaryDto>>> QueryShowsAsync(
        CatalogContext db, ShowSearch search, string? term, string? genre, ShowStatus? status, int page, int pageSize, CancellationToken ct,
        string? tags = null, string? nanogenre = null)
    {
        (page, pageSize) = Normalize(page, pageSize);

        var filtered = db.Shows.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(genre))
        {
            filtered = filtered.Where(s => s.Genres.Contains(genre));
        }
        if (status is not null)
        {
            filtered = filtered.Where(s => s.Status == status);
        }
        foreach (var tag in (tags ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct())
        {
            filtered = filtered.Where(s => s.Tags.Contains(tag));
        }
        if (!string.IsNullOrWhiteSpace(nanogenre))
        {
            filtered = filtered.Where(s => s.Nanogenres.Contains(nanogenre));
        }

        var found = await search.PageAsync(db, filtered, term, page, pageSize, ct);
        return TypedResults.Ok(new PagedResult<ShowSummaryDto>(found.Shows.Select(s => s.ToSummary()).ToList(), page, pageSize, found.Total, found.TitleCount));
    }

    /// <summary>
    /// The catalog's size: counts only, the same for everyone, kept for ten minutes.
    /// </summary>
    private static async Task<Ok<CatalogNumbersDto>> GetNumbersAsync(CatalogContext db, HybridCache cache, CancellationToken ct) =>
        TypedResults.Ok(await cache.GetOrCreateAsync(
            CacheKeys.Numbers,
            async token => new CatalogNumbersDto(await db.Shows.CountAsync(token), await db.Episodes.CountAsync(token), await db.People.CountAsync(token)),
            new HybridCacheEntryOptions { Expiration = TimeSpan.FromMinutes(10), LocalCacheExpiration = TimeSpan.FromMinutes(1) },
            cancellationToken: ct));

    private static async Task<Ok<List<ShowSummaryDto>>> GetTrendingAsync(CatalogContext db, HybridCache cache, CancellationToken ct)
    {
        var trending = await cache.GetOrCreateAsync(
            CacheKeys.Trending,
            async token =>
            {
                var shows = await db.Shows.AsNoTracking()
                    .OrderByDescending(s => s.Popularity)
                    .Take(20)
                    .ToListAsync(token);
                return shows.Select(s => s.ToSummary()).ToList();
            },
            new HybridCacheEntryOptions { Expiration = TimeSpan.FromMinutes(10), LocalCacheExpiration = TimeSpan.FromMinutes(1) },
            cancellationToken: ct);

        return TypedResults.Ok(trending);
    }

    /// <summary>
    /// Summaries for a set of show ids (comma-separated), e.g. to render recommendations or lists.
    /// </summary>
    private static async Task<Ok<List<ShowSummaryDto>>> GetShowsByIdsAsync(CatalogContext db, string ids, CancellationToken ct)
    {
        var showIds = ParseIds(ids);
        var shows = await db.Shows.AsNoTracking().Where(s => showIds.Contains(s.Id)).ToListAsync(ct);

        // Keep the caller's order.
        var ordered = showIds
            .Select(id => shows.FirstOrDefault(s => s.Id == id))
            .OfType<Show>()
            .Select(s => s.ToSummary())
            .ToList();

        return TypedResults.Ok(ordered);
    }

    /// <summary>
    /// The best link for a provider (see <see cref="StreamingServices"/>): the show's page, a search, or the site.
    /// </summary>
    internal static WatchProviderDto WatchLinkFor(WatchProvider provider, string title) =>
        // JustWatch's link goes to the show on the service, through JustWatch; it is used as given.
        provider.Source == WatchSource.JustWatch ? new(provider.ProviderName, provider.Type, provider.Url, WatchLink.Title)
        : StreamingServices.IsTitlePage(provider.Url) ? new(provider.ProviderName, provider.Type, provider.Url, WatchLink.Title)
        : StreamingServices.SearchFor(provider.Url, provider.ProviderName, title) is { } search
            ? new(provider.ProviderName, provider.Type, search, WatchLink.Search)
        : new(provider.ProviderName, provider.Type, provider.Url, provider.Url is null ? null : WatchLink.Site);

    private static async Task<Ok<List<string>>> GetGenresAsync(CatalogContext db, CancellationToken ct)
    {
        var genres = await db.Shows.SelectMany(s => s.Genres).Distinct().OrderBy(g => g).ToListAsync(ct);
        return TypedResults.Ok(genres);
    }

    private static Task<Ok<PagedResult<ShowSummaryDto>>> GetShowsByGenreAsync(
        string genre, CatalogContext db, ShowSearch shows, int page = 1, int pageSize = 20, CancellationToken ct = default) =>
        QueryShowsAsync(db, shows, term: null, genre, status: null, page, pageSize, ct);

    private static (int Page, int PageSize) Normalize(int page, int pageSize) =>
        (Math.Max(1, page), Math.Clamp(pageSize, 1, 100));

    /// <summary>
    /// The ids in a comma-separated list, each once and at most 200; what isn't an id is left out.
    /// </summary>
    internal static List<Guid> ParseIds(string ids) =>
        ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => Guid.TryParse(s, out var g) ? g : Guid.Empty)
            .Where(g => g != Guid.Empty)
            .Distinct()
            .Take(200)
            .ToList();
}
