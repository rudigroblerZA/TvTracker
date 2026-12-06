using TvTracker.UI.Models;

namespace TvTracker.UI.Services;

/// <summary>
/// Insights for signed-in users (the API requires a token).
/// </summary>
public sealed class AnalyticsClient(IHttpClientFactory f, IAccessTokenProvider t, IOfflineStore o, ConnectionState c, ClientInfo i) : ApiClientBase(f, t, o, c, i)
{
    // ---- Taste Match. Opening a match and answering it as a guest need no sign-in: the link is the key.

    public Task<MatchStarted?> StartMatchAsync(CancellationToken ct = default) =>
        SendAsync<MatchStarted>(ApiClients.Analytics, HttpMethod.Post, "api/v1/me/matches", null, ct);

    public Task<List<MyMatch>?> GetMyMatchesAsync(CancellationToken ct = default) =>
        GetAsync<List<MyMatch>>(ApiClients.Analytics, "api/v1/me/matches", ct);

    public Task SetMatchUnnamedAsync(string token, IReadOnlyCollection<Guid> unnamed, CancellationToken ct = default) =>
        SendAsync(ApiClients.Analytics, HttpMethod.Put, $"api/v1/me/matches/{Uri.EscapeDataString(token)}/unnamed", new { unnamed }, ct);

    /// <summary>
    /// Null when the link is unknown, expired or deleted.
    /// </summary>
    public Task<MatchView?> GetMatchAsync(string token, CancellationToken ct = default) =>
        GetAsync<MatchView>(ApiClients.Analytics, $"api/v1/matches/{Uri.EscapeDataString(token)}", ct);

    public Task<MatchView?> AnswerMatchAsGuestAsync(string token, IReadOnlyCollection<Guid> showIds, string? name, CancellationToken ct = default) =>
        SendAsync<MatchView>(ApiClients.Analytics, HttpMethod.Post, $"api/v1/matches/{Uri.EscapeDataString(token)}/picks", new { showIds, name }, ct);

    public Task<MatchView?> AcceptMatchAsync(string token, IReadOnlyCollection<Guid> unnamed, CancellationToken ct = default) =>
        SendAsync<MatchView>(ApiClients.Analytics, HttpMethod.Post, $"api/v1/matches/{Uri.EscapeDataString(token)}/accept", new { unnamed }, ct);

    /// <summary>
    /// A guest who answered and has since signed in attaches the match to their account. Null when it can't be (already
    /// attached, the wrong key, their own match).
    /// </summary>
    public Task<MatchClaimed?> ClaimMatchAsync(string token, string guestKey, CancellationToken ct = default) =>
        SendAsync<MatchClaimed>(ApiClients.Analytics, HttpMethod.Post,
            $"api/v1/matches/{Uri.EscapeDataString(token)}/claim?key={Uri.EscapeDataString(guestKey)}", null, ct);

    /// <param name="guestKey">What a guest was given when they answered; a member needs none.</param>
    public Task DeleteMatchAsync(string token, string? guestKey = null, CancellationToken ct = default) =>
        SendAsync(ApiClients.Analytics, HttpMethod.Delete,
            $"api/v1/matches/{Uri.EscapeDataString(token)}{(guestKey is null ? "" : $"?key={Uri.EscapeDataString(guestKey)}")}", null, ct);

    public Task<ShowInsights?> GetShowInsightsAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<ShowInsights>(ApiClients.Analytics, $"api/v1/shows/{showId}/insights", ct, cacheForOffline: true);

    /// <summary>
    /// Seasons that just ended (3 to 45 days after their finale), newest finale first.
    /// </summary>
    public Task<List<SeasonVerdictItem>?> GetSeasonVerdictsAsync(int limit = 20, CancellationToken ct = default) =>
        GetAsync<List<SeasonVerdictItem>>(ApiClients.Analytics, $"api/v1/insights/season-verdicts?limit={limit}", ct, cacheForOffline: true);

    public Task<List<PremiereItem>?> GetPremieresAsync(int days = 60, string sort = "date", CancellationToken ct = default) =>
        GetAsync<List<PremiereItem>>(ApiClients.Analytics, $"api/v1/insights/premieres?days={days}&sort={sort}", ct, cacheForOffline: true);

    public Task<List<TopEpisodeItem>?> GetTopEpisodesAsync(string? genre = null, int limit = 20, CancellationToken ct = default)
    {
        var url = $"api/v1/insights/top-episodes?limit={limit}";
        if (!string.IsNullOrWhiteSpace(genre)) url += $"&genre={Uri.EscapeDataString(genre)}";
        return GetAsync<List<TopEpisodeItem>>(ApiClients.Analytics, url, ct, cacheForOffline: true);
    }

    /// <param name="list">"hidden-gems", "most-consistent", "rollercoasters" or "best-finales".</param>
    public Task<List<DiscoveryItem>?> GetDiscoveryAsync(string list, string? genre = null, int limit = 20, CancellationToken ct = default)
    {
        var url = $"api/v1/insights/discover/{list}?limit={limit}";
        if (!string.IsNullOrWhiteSpace(genre)) url += $"&genre={Uri.EscapeDataString(genre)}";
        return GetAsync<List<DiscoveryItem>>(ApiClients.Analytics, url, ct, cacheForOffline: true);
    }

    /// <summary>
    /// Null for anyone without a fingerprint (fewer than two shows created or developed).
    /// </summary>
    public Task<CreatorFingerprint?> GetCreatorFingerprintAsync(Guid personId, CancellationToken ct = default) =>
        GetAsync<CreatorFingerprint>(ApiClients.Analytics, $"api/v1/people/{personId}/fingerprint", ct, cacheForOffline: true);

    public Task<PersonInsights?> GetPersonInsightsAsync(Guid personId, CancellationToken ct = default) =>
        GetAsync<PersonInsights>(ApiClients.Analytics, $"api/v1/people/{personId}/insights", ct, cacheForOffline: true);

    /// <summary>
    /// Tags of up to 100 shows; shows without insights yet are missing from the result.
    /// </summary>
    public Task<Dictionary<Guid, List<ShowTag>>?> GetTagsAsync(IEnumerable<Guid> showIds, CancellationToken ct = default) =>
        GetAsync<Dictionary<Guid, List<ShowTag>>>(ApiClients.Analytics, $"api/v1/insights/tags?ids={string.Join(',', showIds)}", ct);

    /// <summary>
    /// "Will you finish it?" for every show the user is part-way through.
    /// </summary>
    public Task<List<FinishOutlook>?> GetFinishOutlooksAsync(CancellationToken ct = default) =>
        GetAsync<List<FinishOutlook>>(ApiClients.Analytics, "api/v1/me/finish-outlook", ct);

    /// <summary>
    /// The TV time machine: this week in TV history, or one date's week.
    /// </summary>
    /// <param name="date">A past date to travel to; null for this week in every past year.</param>
    /// <param name="timeZone">The user's profile time zone, whose calendar days make up the weeks; null for UTC.</param>
    public Task<TimeMachine?> GetTimeMachineAsync(DateOnly? date, string? timeZone, CancellationToken ct = default)
    {
        var query = new List<string>();
        if (date is { } d) query.Add($"date={d:yyyy-MM-dd}");
        if (!string.IsNullOrEmpty(timeZone)) query.Add($"tz={Uri.EscapeDataString(timeZone)}");
        return GetAsync<TimeMachine>(ApiClients.Analytics, "api/v1/insights/time-machine" + (query.Count > 0 ? "?" + string.Join('&', query) : ""), ct);
    }

    /// <summary>
    /// "Will you finish it?" for one show; null when the user hasn't started it or is caught up.
    /// </summary>
    public Task<FinishOutlook?> GetFinishOutlookAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<FinishOutlook>(ApiClients.Analytics, $"api/v1/shows/{showId}/finish-outlook", ct);

    /// <summary>
    /// Running shows the user is caught up on, with when each is back.
    /// </summary>
    public Task<ShowCall?> GetShowCallAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<ShowCall>(ApiClients.Analytics, $"api/v1/shows/{showId}/call", ct);

    public Task<ShowCall?> SetShowCallAsync(Guid showId, double rating, CancellationToken ct = default) =>
        SendAsync<ShowCall>(ApiClients.Analytics, HttpMethod.Put, $"api/v1/shows/{showId}/call", new { rating }, ct);

    public Task DeleteShowCallAsync(Guid showId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Analytics, HttpMethod.Delete, $"api/v1/shows/{showId}/call", null, ct);

    /// <summary>
    /// The user's season calls, their record against the model, and followed shows to call next.
    /// </summary>
    public Task<MyCalls?> GetMyCallsAsync(CancellationToken ct = default) =>
        GetAsync<MyCalls>(ApiClients.Analytics, "api/v1/me/calls", ct);

    public Task<WaitingRoom?> GetWaitingRoomAsync(CancellationToken ct = default) =>
        GetAsync<WaitingRoom>(ApiClients.Analytics, "api/v1/me/waiting", ct, cacheForOffline: true);

    /// <summary>
    /// While you wait: finished shows that fit before each show the user is caught up on is back; null while the flag is off.
    /// </summary>
    public Task<WhileYouWait?> GetWhileYouWaitAsync(string? timeZone, CancellationToken ct = default) =>
        GetAsync<WhileYouWait>(ApiClients.Analytics, "api/v1/me/while-you-wait" + (string.IsNullOrEmpty(timeZone) ? "" : $"?tz={Uri.EscapeDataString(timeZone)}"), ct, cacheForOffline: true);

    /// <summary>
    /// Network report cards, most shows first, with the whole catalog as the baseline.
    /// </summary>
    public Task<NetworkReportCards?> GetNetworkReportsAsync(CancellationToken ct = default) =>
        GetAsync<NetworkReportCards>(ApiClients.Analytics, "api/v1/insights/networks", ct, cacheForOffline: true);

    /// <summary>
    /// The services behind the networks, logos and prices; null while the your-services flag is off.
    /// </summary>
    public Task<ServiceDirectory?> GetServiceDirectoryAsync(CancellationToken ct = default) =>
        GetAsync<ServiceDirectory>(ApiClients.Analytics, "api/v1/networks/services", ct, cacheForOffline: true);

    public Task<MyServices?> GetMyServicesAsync(CancellationToken ct = default) =>
        GetAsync<MyServices>(ApiClients.Analytics, "api/v1/me/services", ct);

    public Task<MyServices?> SetMyServicesAsync(IReadOnlyCollection<string> services, CancellationToken ct = default) =>
        SendAsync<MyServices>(ApiClients.Analytics, HttpMethod.Put, "api/v1/me/services", new { services }, ct);

    public Task<ServicesReport?> GetServicesReportAsync(CancellationToken ct = default) =>
        GetAsync<ServicesReport>(ApiClients.Analytics, "api/v1/me/services/report", ct);

    /// <summary>
    /// The viewer's spoiler risk per show; null while the spoiler-watch flag is off.
    /// </summary>
    public Task<SpoilerWatch?> GetSpoilerWatchAsync(CancellationToken ct = default) =>
        GetAsync<SpoilerWatch>(ApiClients.Analytics, "api/v1/me/spoiler-watch", ct);

    /// <summary>
    /// The user's relationship status with each show they follow or started; null while the its-complicated flag is off.
    /// </summary>
    public Task<Relationships?> GetRelationshipsAsync(CancellationToken ct = default) =>
        GetAsync<Relationships>(ApiClients.Analytics, "api/v1/me/relationships", ct);

    /// <summary>
    /// When the user watches, from their last year of watches; null while the tv-clock flag is off.
    /// </summary>
    public Task<TvClock?> GetTvClockAsync(string? timeZone, CancellationToken ct = default) =>
        GetAsync<TvClock>(ApiClients.Analytics, "api/v1/me/tv-clock" + (string.IsNullOrEmpty(timeZone) ? "" : $"?tz={Uri.EscapeDataString(timeZone)}"), ct);

    /// <summary>
    /// The caller's streaks, in their time zone; null while the streaks flag is off.
    /// </summary>
    public Task<Streaks?> GetStreaksAsync(string? timeZone, CancellationToken ct = default) =>
        GetAsync<Streaks>(ApiClients.Analytics, "api/v1/me/streaks" + (string.IsNullOrEmpty(timeZone) ? "" : $"?tz={Uri.EscapeDataString(timeZone)}"), ct);

    /// <summary>
    /// Your TV life, from the year the user says they were born; null while the tv-life flag is off.
    /// </summary>
    public Task<TvLife?> GetTvLifeAsync(int born, string? timeZone, CancellationToken ct = default) =>
        GetAsync<TvLife>(ApiClients.Analytics, $"api/v1/me/tv-life?born={born}" + (string.IsNullOrEmpty(timeZone) ? "" : $"&tz={Uri.EscapeDataString(timeZone)}"), ct);

    /// <summary>
    /// The user's year in TV; the latest year with viewing when <paramref name="year"/> is null.
    /// </summary>
    public Task<YearInTv?> GetYearInTvAsync(int? year, string? timeZone, CancellationToken ct = default)
    {
        var query = new List<string>();
        if (year is { } y) query.Add($"year={y}");
        if (!string.IsNullOrEmpty(timeZone)) query.Add($"tz={Uri.EscapeDataString(timeZone)}");
        return GetAsync<YearInTv>(ApiClients.Analytics, "api/v1/me/year" + (query.Count > 0 ? "?" + string.Join('&', query) : ""), ct);
    }

    /// <summary>
    /// The user's taste twins and what they loved; nothing shown with fewer than five twins.
    /// </summary>
    public Task<TasteTwins?> GetTasteTwinsAsync(CancellationToken ct = default) =>
        GetAsync<TasteTwins>(ApiClients.Analytics, "api/v1/me/taste-twins", ct, cacheForOffline: true);

    /// <summary>
    /// The caller's loved and known shows, for From the makers you love.
    /// </summary>
    public Task<LovedShows?> GetLovedShowsAsync(CancellationToken ct = default) =>
        GetAsync<LovedShows>(ApiClients.Analytics, "api/v1/me/loved", ct);

    /// <summary>
    /// Shows where actors from the user's favourites work together again (the reunion radar).
    /// </summary>
    public Task<ReunionRadar?> GetReunionsAsync(CancellationToken ct = default) =>
        GetAsync<ReunionRadar>(ApiClients.Analytics, "api/v1/me/reunions", ct, cacheForOffline: true);

    public Task<Taste?> GetTasteAsync(string? timeZone = null, CancellationToken ct = default) =>
        GetAsync<Taste>(ApiClients.Analytics, "api/v1/me/taste" + (string.IsNullOrEmpty(timeZone) ? "" : $"?tz={Uri.EscapeDataString(timeZone)}"), ct, cacheForOffline: true);

    /// <summary>
    /// "Previously on…" for one show, cut to <paramref name="minutes"/>; null when the user hasn't watched it, or has seen it all and nothing more is coming.
    /// </summary>
    public Task<Refresher?> GetRefresherAsync(Guid showId, int minutes = 120, CancellationToken ct = default) =>
        GetAsync<Refresher>(ApiClients.Analytics, $"api/v1/shows/{showId}/refresher?minutes={minutes}", ct);

    /// <summary>
    /// Followed shows the user has had a long break from, with something to go back to.
    /// </summary>
    public Task<List<Refresher>?> GetRefreshersAsync(CancellationToken ct = default) =>
        GetAsync<List<Refresher>>(ApiClients.Analytics, "api/v1/me/refreshers", ct);

    /// <summary>
    /// The catch-up plan for one show; null when no new season is due soon or the user is caught up.
    /// </summary>
    /// <param name="cut">Plan the weeks along the essential cut, when the show has one.</param>
    public Task<CatchUpPlan?> GetCatchUpAsync(Guid showId, bool cut = false, CancellationToken ct = default) =>
        GetAsync<CatchUpPlan>(ApiClients.Analytics, $"api/v1/shows/{showId}/catch-up?cut={(cut ? "true" : "false")}", ct);

    /// <summary>
    /// Followed shows with a new season coming and episodes to catch up on first.
    /// </summary>
    public Task<List<CatchUpPlan>?> GetCatchUpsAsync(CancellationToken ct = default) =>
        GetAsync<List<CatchUpPlan>>(ApiClients.Analytics, "api/v1/me/catch-up", ct);

    /// <summary>
    /// For each actor in the show's cast, the other shows the user has seen them in.
    /// </summary>
    public Task<KnownFaces?> GetKnownFacesAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<KnownFaces>(ApiClients.Analytics, $"api/v1/shows/{showId}/known-faces", ct);

    /// <summary>
    /// "Is it worth going back?"; null unless the user dropped the show.
    /// </summary>
    public Task<Comeback?> GetComebackAsync(Guid showId, CancellationToken ct = default) =>
        GetAsync<Comeback>(ApiClients.Analytics, $"api/v1/shows/{showId}/comeback", ct);

    /// <summary>
    /// The user's backlog, triaged: followed shows not started, and dropped ones.
    /// </summary>
    public Task<Backlog?> GetBacklogAsync(CancellationToken ct = default) =>
        GetAsync<Backlog>(ApiClients.Analytics, "api/v1/me/backlog", ct, cacheForOffline: true);

    /// <summary>
    /// Finished shows to watch start to end in <paramref name="hours"/>.
    /// </summary>
    public Task<TimeOff?> GetTimeOffAsync(int hours, CancellationToken ct = default) =>
        GetAsync<TimeOff>(ApiClients.Analytics, $"api/v1/me/time-off?hours={hours}", ct);

    /// <param name="level">"light", "lean" or "essentials".</param>
    public Task<EssentialCut?> GetEssentialCutAsync(Guid showId, string level = "lean", CancellationToken ct = default) =>
        GetAsync<EssentialCut>(ApiClients.Analytics, $"api/v1/shows/{showId}/essential-cut?level={level}", ct, cacheForOffline: true);
}
