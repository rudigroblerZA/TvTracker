using TvTracker.UI.Models;

namespace TvTracker.UI.Services;

public sealed class CatalogClient(IHttpClientFactory f, IAccessTokenProvider t, IOfflineStore o, ConnectionState c, ClientInfo i) : ApiClientBase(f, t, o, c, i)
{
    /// <param name="tag">A show tag key (see <see cref="Components.ShowTagOptions"/>), e.g. "bingeable".</param>
    public Task<PagedResult<ShowSummary>?> SearchAsync(string? search, string? genre = null, int page = 1, string? tag = null,
        string? nanogenre = null, CancellationToken ct = default)
    {
        var query = $"api/v1/shows?page={page}&pageSize=24";
        if (!string.IsNullOrWhiteSpace(search)) query += $"&search={Uri.EscapeDataString(search)}";
        if (!string.IsNullOrWhiteSpace(genre)) query += $"&genre={Uri.EscapeDataString(genre)}";
        if (!string.IsNullOrWhiteSpace(tag)) query += $"&tags={Uri.EscapeDataString(tag)}";
        if (!string.IsNullOrWhiteSpace(nanogenre)) query += $"&nanogenre={Uri.EscapeDataString(nanogenre)}";
        return GetAsync<PagedResult<ShowSummary>>(ApiClients.Catalog, query, ct);
    }

    /// <summary>
    /// Every nanogenre the catalog has discovered, largest first.
    /// </summary>
    public Task<List<NanogenreSummary>?> GetNanogenresAsync(CancellationToken ct = default) =>
        GetAsync<List<NanogenreSummary>>(ApiClients.Catalog, "api/v1/nanogenres", ct, cacheForOffline: true);

    /// <summary>
    /// A nanogenre and its shows; null when the slug no longer exists.
    /// </summary>
    public Task<NanogenreDetail?> GetNanogenreAsync(string slug, CancellationToken ct = default) =>
        GetAsync<NanogenreDetail>(ApiClients.Catalog, $"api/v1/nanogenres/{Uri.EscapeDataString(slug)}", ct, cacheForOffline: true);

    /// <summary>
    /// From the same creators: the other shows by the show's creators and developers.
    /// </summary>
    public Task<ShowMakers?> GetMakersAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<ShowMakers>(ApiClients.Catalog, $"api/v1/shows/{showId}/makers", ct, cacheForOffline: true);

    /// <summary>
    /// From the makers you love, from the loved and known shows Analytics gives (<see cref="AnalyticsClient.GetLovedShowsAsync"/>).
    /// </summary>
    public Task<MakersForYou?> GetMakersForYouAsync(LovedShows loved, CancellationToken ct = default) =>
        SendAsync<MakersForYou>(ApiClients.Catalog, HttpMethod.Post, "api/v1/makers/for-you", loved, ct);

    /// <summary>
    /// Where a show's cast went next; null while the cast-afterwards flag is off.
    /// </summary>
    public Task<ShowAfterwards?> GetAfterwardsAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<ShowAfterwards>(ApiClients.Catalog, $"api/v1/shows/{showId}/afterwards", ct, cacheForOffline: true);

    /// <summary>
    /// A show's memorable lines from Wikiquote; null when it has none, or the memorable-lines flag is off.
    /// </summary>
    public Task<ShowQuotes?> GetShowQuotesAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<ShowQuotes>(ApiClients.Catalog, $"api/v1/shows/{showId}/quotes", ct, cacheForOffline: true);

    /// <summary>
    /// An episode's memorable lines; null when its show has none, or the flag is off.
    /// </summary>
    public Task<EpisodeQuotes?> GetEpisodeQuotesAsync(Guid episodeId, CancellationToken ct = default) =>
        GetAsync<EpisodeQuotes>(ApiClients.Catalog, $"api/v1/episodes/{episodeId}/quotes", ct, cacheForOffline: true);

    /// <summary>
    /// A round of Who said it? from the given watched episodes (popular shows' first episodes when none fit); null while the flag is off.
    /// </summary>
    public Task<WhoSaidItRound?> GetWhoSaidItAsync(IReadOnlyList<Guid> watchedEpisodeIds, CancellationToken ct = default) =>
        SendAsync<WhoSaidItRound>(ApiClients.Catalog, HttpMethod.Post, "api/v1/quiz/who-said-it", new { episodeIds = watchedEpisodeIds }, ct);

    /// <summary>
    /// Where a show is set; null when Wikidata knows no setting for it, or the tv-atlas flag is off.
    /// </summary>
    public Task<ShowSettings?> GetShowSettingsAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<ShowSettings>(ApiClients.Catalog, $"api/v1/shows/{showId}/settings", ct, cacheForOffline: true);

    /// <summary>
    /// The TV atlas for the given shows (the user's), or the catalog's most popular when none: where they're set, or with
    /// <paramref name="filmed"/>, where they were filmed. Null while the flag is off.
    /// </summary>
    public Task<Atlas?> GetAtlasAsync(IReadOnlyList<Guid> showIds, bool filmed = false, CancellationToken ct = default) =>
        SendAsync<Atlas>(ApiClients.Catalog, HttpMethod.Post, "api/v1/atlas", new { showIds, kind = filmed ? "filmed" : "set" }, ct);

    /// <summary>
    /// A show's episode lengths season by season; null with fewer than two seasons to compare, or the flag off.
    /// </summary>
    public Task<EpisodeLengths?> GetEpisodeLengthsAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<EpisodeLengths>(ApiClients.Catalog, $"api/v1/shows/{showId}/episode-lengths", ct, cacheForOffline: true);

    /// <summary>
    /// The shows whose episodes grew or shrank the most; null while the flag is off.
    /// </summary>
    public Task<EpisodeLengthLists?> GetEpisodeLengthListsAsync(CancellationToken ct = default) =>
        GetAsync<EpisodeLengthLists>(ApiClients.Catalog, "api/v1/episode-lengths", ct, cacheForOffline: true);

    /// <summary>
    /// A show's waits between seasons, and for a running show how long since its last episode; null with the flag off.
    /// </summary>
    public Task<SeasonGaps?> GetSeasonGapsAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<SeasonGaps>(ApiClients.Catalog, $"api/v1/shows/{showId}/season-gaps", ct, cacheForOffline: true);

    /// <summary>
    /// Milestone episodes coming up and just aired; story shows only unless <paramref name="all"/>. Null with the flag off.
    /// </summary>
    public Task<Milestones?> GetMilestonesAsync(bool all = false, CancellationToken ct = default) =>
        GetAsync<Milestones>(ApiClients.Catalog, $"api/v1/milestones{(all ? "?all=true" : "")}", ct, cacheForOffline: true);

    /// <summary>
    /// A show's main cast born outside the country it's set in; null when it isn't set in one country, or with the flag off.
    /// </summary>
    public Task<ShowCastOrigins?> GetCastOriginsAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<ShowCastOrigins>(ApiClients.Catalog, $"api/v1/shows/{showId}/cast-origins", ct, cacheForOffline: true);

    /// <summary>
    /// Far from home's lists; null with the flag off.
    /// </summary>
    public Task<FarFromHome?> GetFarFromHomeAsync(CancellationToken ct = default) =>
        GetAsync<FarFromHome>(ApiClients.Catalog, "api/v1/far-from-home", ct, cacheForOffline: true);

    /// <summary>
    /// Bring your history: catalog ids for up to 10 shows of an export, importing missing ones; null with the flag off.
    /// </summary>
    public Task<HistoryResolveResult?> ResolveHistoryAsync(IReadOnlyList<HistoryShowRequest> shows, CancellationToken ct = default) =>
        SendAsync<HistoryResolveResult>(ApiClients.Catalog, HttpMethod.Post, "api/v1/history/resolve", new { shows }, ct);

    /// <summary>
    /// Other shows with this show's title (remakes, revivals, namesakes); null with the flag off.
    /// </summary>
    public Task<ShowNamesakes?> GetNamesakesAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<ShowNamesakes>(ApiClients.Catalog, $"api/v1/shows/{showId}/namesakes", ct, cacheForOffline: true);

    /// <summary>
    /// Same name's lists across the catalog; null with the flag off.
    /// </summary>
    public Task<NamesakeLists?> GetNamesakeListsAsync(CancellationToken ct = default) =>
        GetAsync<NamesakeLists>(ApiClients.Catalog, "api/v1/namesakes", ct, cacheForOffline: true);

    /// <summary>
    /// The catalog's actors born on <paramref name="date"/>'s day of the year; null while the flag is off.
    /// </summary>
    public Task<Birthdays?> GetBirthdaysAsync(DateOnly date, CancellationToken ct = default) =>
        GetAsync<Birthdays>(ApiClients.Catalog, $"api/v1/birthdays?date={date:yyyy-MM-dd}", ct, cacheForOffline: true);

    /// <summary>
    /// A show's episode ratings by season; null when there's too little to chart or the flag is off.
    /// </summary>
    public Task<EpisodeGrid?> GetEpisodeGridAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<EpisodeGrid>(ApiClients.Catalog, $"api/v1/shows/{showId}/episode-grid", ct, cacheForOffline: true);

    /// <summary>
    /// A show's episode-title formula; null when it has none or the flag is off.
    /// </summary>
    public Task<TitleFormula?> GetTitleFormulaAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<TitleFormula>(ApiClients.Catalog, $"api/v1/shows/{showId}/title-formula", ct, cacheForOffline: true);

    /// <summary>
    /// Shows whose episode titles follow a formula; null while the flag is off.
    /// </summary>
    public Task<TitleFormulaLists?> GetTitleFormulasAsync(CancellationToken ct = default) =>
        GetAsync<TitleFormulaLists>(ApiClients.Catalog, "api/v1/title-formulas", ct, cacheForOffline: true);

    /// <summary>
    /// The most common characters' first names, overall and by decade; null while the flag is off.
    /// </summary>
    public Task<NameTop?> GetCharacterNamesAsync(CancellationToken ct = default) =>
        GetAsync<NameTop>(ApiClients.Catalog, "api/v1/character-names", ct, cacheForOffline: true);

    /// <summary>
    /// TV characters with this first name (or surname); null while the flag is off.
    /// </summary>
    public Task<NameReport?> GetCharacterNameAsync(string name, CancellationToken ct = default) =>
        GetAsync<NameReport>(ApiClients.Catalog, $"api/v1/character-names/{Uri.EscapeDataString(name)}", ct);

    /// <summary>
    /// A show's cast ages at its latest episode; null with the flag off.
    /// </summary>
    public Task<CastAges?> GetCastAgesAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<CastAges>(ApiClients.Catalog, $"api/v1/shows/{showId}/cast-ages", ct, cacheForOffline: true);

    /// <summary>
    /// Who grew up on screen, and the youngest and oldest casts; null while the flag is off.
    /// </summary>
    public Task<CastAgeLists?> GetCastAgeListsAsync(CancellationToken ct = default) =>
        GetAsync<CastAgeLists>(ApiClients.Catalog, "api/v1/cast-ages", ct, cacheForOffline: true);

    /// <summary>
    /// The longest waits between seasons, revivals, and shows still waiting; null while the flag is off.
    /// </summary>
    public Task<SeasonGapLists?> GetSeasonGapListsAsync(CancellationToken ct = default) =>
        GetAsync<SeasonGapLists>(ApiClients.Catalog, "api/v1/season-gaps", ct, cacheForOffline: true);

    /// <summary>
    /// The shortest actor chain between two shows; null when none within six degrees, or the flag is off.
    /// </summary>
    public Task<DegreesResult?> GetDegreesAsync(Guid from, Guid to, CancellationToken ct = default) =>
        GetAsync<DegreesResult>(ApiClients.Catalog, $"api/v1/degrees?from={from}&to={to}", ct);

    public Task<DegreesChallenge?> GetDegreesChallengeAsync(CancellationToken ct = default) =>
        GetAsync<DegreesChallenge>(ApiClients.Catalog, "api/v1/degrees/challenge", ct);

    /// <summary>
    /// Guess the show for a day (the device's date); null while the flag is off or there's no puzzle that day.
    /// </summary>
    public Task<Puzzle?> GetPuzzleAsync(DateOnly date, CancellationToken ct = default) =>
        GetAsync<Puzzle>(ApiClients.Catalog, $"api/v1/puzzles/{date:yyyy-MM-dd}", ct);

    public Task<PuzzleGuess?> GuessPuzzleAsync(DateOnly date, Guid showId, int attempt, CancellationToken ct = default) =>
        SendAsync<PuzzleGuess>(ApiClients.Catalog, HttpMethod.Post, $"api/v1/puzzles/{date:yyyy-MM-dd}/guesses", new { showId, attempt }, ct);

    /// <summary>
    /// The holidays with episodes made for them, the next one first.
    /// </summary>
    public Task<List<HolidaySummary>?> GetHolidaysAsync(CancellationToken ct = default) =>
        GetAsync<List<HolidaySummary>>(ApiClients.Catalog, "api/v1/holidays", ct);

    /// <summary>
    /// A holiday's episodes: of the given shows (all of them), or the best known across the catalog.
    /// </summary>
    public Task<Holiday?> GetHolidayAsync(string key, IReadOnlyList<Guid>? showIds = null, CancellationToken ct = default) =>
        showIds is null
            ? GetAsync<Holiday>(ApiClients.Catalog, $"api/v1/holidays/{Uri.EscapeDataString(key)}", ct)
            : SendAsync<Holiday>(ApiClients.Catalog, HttpMethod.Post, $"api/v1/holidays/{Uri.EscapeDataString(key)}/shows", new { ShowIds = showIds }, ct);

    public Task<CatalogNumbers?> GetNumbersAsync(CancellationToken ct = default) =>
        GetAsync<CatalogNumbers>(ApiClients.Catalog, "api/v1/numbers", ct, cacheForOffline: true);

    public Task<List<ShowSummary>?> GetTrendingAsync(CancellationToken ct = default) =>
        GetAsync<List<ShowSummary>>(ApiClients.Catalog, "api/v1/shows/trending", ct, cacheForOffline: true);

    public Task<ShowDetail?> GetShowAsync(Guid id, string? region = null, CancellationToken ct = default) =>
        GetAsync<ShowDetail>(ApiClients.Catalog, $"api/v1/shows/{id}?region={Uri.EscapeDataString(region ?? "US")}", ct, cacheForOffline: true);

    public Task<PersonDetail?> GetPersonAsync(Guid id, CancellationToken ct = default) =>
        GetAsync<PersonDetail>(ApiClients.Catalog, $"api/v1/people/{id}", ct, cacheForOffline: true);

    public Task<SeasonDetail?> GetSeasonAsync(Guid showId, int number, CancellationToken ct = default) =>
        GetAsync<SeasonDetail>(ApiClients.Catalog, $"api/v1/shows/{showId}/seasons/{number}", ct, cacheForOffline: true);

    public Task<Episode?> GetEpisodeAsync(Guid id, CancellationToken ct = default) =>
        GetAsync<Episode>(ApiClients.Catalog, $"api/v1/episodes/{id}", ct, cacheForOffline: true);

    public Task<List<string>?> GetGenresAsync(CancellationToken ct = default) =>
        GetAsync<List<string>>(ApiClients.Catalog, "api/v1/genres", ct, cacheForOffline: true);

    public Task<List<UniverseSummary>?> GetUniversesAsync(CancellationToken ct = default) =>
        GetAsync<List<UniverseSummary>>(ApiClients.Catalog, "api/v1/universes", ct, cacheForOffline: true);

    /// <summary>
    /// The universe the show is in; null when it shares characters with no other show.
    /// </summary>
    public Task<Universe?> GetUniverseAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<Universe>(ApiClients.Catalog, $"api/v1/shows/{showId}/universe", ct, cacheForOffline: true);

    /// <summary>
    /// How well each show fits a mood, 0-1 within the set (Catalog's semantic-search vectors).
    /// </summary>
    public Task<MoodResponse?> GetMoodFitsAsync(string mood, IReadOnlyCollection<Guid> showIds, CancellationToken ct = default) =>
        SendAsync<MoodResponse>(ApiClients.Catalog, HttpMethod.Post, "api/v1/shows/mood", new { mood, showIds }, ct);

    /// <summary>
    /// Every show where the person plays the character they play in <paramref name="showId"/>.
    /// </summary>
    public Task<CharacterTrail?> GetCharacterTrailAsync(Guid personId, Guid showId, CancellationToken ct = default) =>
        GetAsync<CharacterTrail>(ApiClients.Catalog, $"api/v1/people/{personId}/characters/{showId}", ct, cacheForOffline: true);

    /// <summary>
    /// Crossover events in the next 30 days involving any of the shows (the user's follows).
    /// </summary>
    public Task<List<Crossover>?> GetCrossoversAsync(IReadOnlyList<Guid> showIds, CancellationToken ct = default) =>
        SendAsync<List<Crossover>>(ApiClients.Catalog, HttpMethod.Post, "api/v1/crossovers", new { showIds }, ct);

    public Task<WatchOrder?> GetWatchOrderAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<WatchOrder>(ApiClients.Catalog, $"api/v1/shows/{showId}/universe/watch-order", ct, cacheForOffline: true);

    /// <summary>
    /// People in the catalog's casts whose name matches, best known first.
    /// </summary>
    public Task<List<PersonMatch>?> SearchPeopleAsync(string term, CancellationToken ct = default) =>
        GetAsync<List<PersonMatch>>(ApiClients.Catalog, $"api/v1/people/search?q={Uri.EscapeDataString(term)}", ct);

    /// <summary>
    /// Catalog shows whose title contains the term, for suggest-as-you-type pickers; no provider import.
    /// </summary>
    public Task<List<ShowSummary>?> SuggestAsync(string term, CancellationToken ct = default) =>
        GetAsync<List<ShowSummary>>(ApiClients.Catalog, $"api/v1/shows/suggest?q={Uri.EscapeDataString(term)}", ct);

    /// <param name="lean">0-100, how much like <paramref name="a"/>.</param>
    public Task<Blend?> GetBlendAsync(Guid a, Guid b, int lean = 50, CancellationToken ct = default) =>
        GetAsync<Blend>(ApiClients.Catalog, $"api/v1/shows/blend?a={a}&b={b}&lean={lean}", ct);

    /// <summary>
    /// The shows that fit all of the given three to five shows.
    /// </summary>
    public Task<Mixtape?> GetMixtapeAsync(IReadOnlyCollection<Guid> showIds, CancellationToken ct = default) =>
        GetAsync<Mixtape>(ApiClients.Catalog, $"api/v1/shows/mixtape?ids={string.Join(',', showIds)}", ct);
}
